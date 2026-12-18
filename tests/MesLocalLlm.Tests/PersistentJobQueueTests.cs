using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using MesLocalLlm.Agents.Clients;
using MesLocalLlm.Agents.Workflows;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace MesLocalLlm.Tests;

/// <summary>
/// T1 acceptance tests: worker restart during local analysis reclaims expired lease and produces
/// the final result strictly once; uncertain external Frontier calls are never auto-replayed (G4).
/// </summary>
public sealed class PersistentJobQueueTests
{
    private const string PolicyText = """
        MESGUARD SIGORTA A.S. - KASKO POLICESI
        Police No: MSG-2026-K-884120
        Teminat Limiti: 1.450.000 TL | Prim Tutari: 24.800 TL
        """;

    private const string ClassJson = """
        { "category": "Policy", "confidence": 0.95, "policyNumber": "MSG-2026-K-884120", "claimNumber": null, "totalAmountTry": 24800, "summary": "Valid policy." }
        """;

    private const string AuditJson = """
        { "complianceStatus": "Compliant", "riskLevel": "Low", "findings": ["Mandatory fields present"], "requiresFrontierEscalation": false, "auditSummary": "Compliant." }
        """;

    [Fact]
    public async Task WorkerRestartDuringLocalAnalysis_ReclaimsExpiredLease_AndProducesSingleFinalResult()
    {
        using var fixture = new TestDatabase();
        var t0 = new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
        Guid docId;
        Guid jobId;

        await using (var db = fixture.CreateContext())
        {
            var doc = new InsuranceDocument
            {
                FileName = "queued_policy.pdf",
                Sha256Hash = "t1-hash",
                ExtractedText = PolicyText,
                PageCount = 1,
                Status = ProcessingStatus.Queued
            };
            db.Documents.Add(doc);
            await db.SaveChangesAsync();
            docId = doc.Id;

            var queue = new DocumentJobQueueService(db);
            var job = await queue.EnqueueAsync(docId, requestFrontierEscalation: false, overridePolicy: DataEgressPolicy.LocalOnly);
            jobId = job.Id;

            // Worker 1 claims the job, writes a partial step, and crashes before completing.
            var claimedByWorker1 = await queue.TryClaimNextJobAsync("worker-1", TimeSpan.FromMinutes(2), nowUtc: t0);
            Assert.NotNull(claimedByWorker1);
            Assert.Equal(JobStatus.Claimed, claimedByWorker1!.Status);

            doc.Status = ProcessingStatus.Processing;
            doc.AgentSteps.Add(new AgentStepLog { InsuranceDocumentId = docId, StepOrder = 1, AgentName = "LocalClassifierAgent", ModelName = "local" });
            await db.SaveChangesAsync();
        }

        // Before lease expires, Worker 2 cannot steal the active job.
        await using (var dbBefore = fixture.CreateContext())
        {
            var queue = new DocumentJobQueueService(dbBefore);
            Assert.Null(await queue.TryClaimNextJobAsync("worker-2", TimeSpan.FromMinutes(2), nowUtc: t0.AddMinutes(1)));
        }

        // After lease expires, Worker 2 reclaims and completes cleanly with strictly one final result.
        await using (var dbAfter = fixture.CreateContext())
        {
            var queue = new DocumentJobQueueService(dbAfter);
            var reclaimed = await queue.TryClaimNextJobAsync("worker-2", TimeSpan.FromMinutes(2), nowUtc: t0.AddMinutes(3));
            Assert.NotNull(reclaimed);
            Assert.Equal(jobId, reclaimed!.Id);
            Assert.Equal("worker-2", reclaimed.WorkerId);
            Assert.Equal(2, reclaimed.AttemptCount);

            var workflow = CreateWorkflow(dbAfter, [ClassJson, AuditJson]);
            var finished = await queue.ExecuteClaimedJobAsync(reclaimed.Id, workflow);

            Assert.Equal(JobStatus.Completed, finished.Status);
            Assert.Equal("Completed", finished.Stage);
        }

        await using var verifyDb = fixture.CreateContext();
        var finalDoc = await verifyDb.Documents.Include(d => d.AgentSteps).SingleAsync(d => d.Id == docId);
        Assert.Equal(ProcessingStatus.Completed, finalDoc.Status);
        Assert.Equal(ComplianceStatus.Compliant, finalDoc.ComplianceStatus);
        // Incomplete draft step from Worker 1 was cleaned before retry: strictly 2 final steps remain!
        Assert.Equal(2, finalDoc.AgentSteps.Count);
    }

    [Fact]
    public async Task UncertainExternalFrontierCall_IsNeverAutoReclaimedAfterRestart()
    {
        using var fixture = new TestDatabase();
        var t0 = new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

        await using var db = fixture.CreateContext();
        var doc = new InsuranceDocument
        {
            FileName = "frontier_interrupted.pdf",
            Sha256Hash = "t1-g4-hash",
            ExtractedText = PolicyText,
            Status = ProcessingStatus.Processing,
            DataLeftNetwork = true
        };
        db.Documents.Add(doc);
        db.ProcessingJobs.Add(new DocumentProcessingJob
        {
            DocumentId = doc.Id,
            RequestFrontierEscalation = true,
            Status = JobStatus.Claimed,
            Stage = "FrontierEscalation",
            WorkerId = "worker-crashed",
            LeaseExpiresAtUtc = t0.AddMinutes(-5),
            AttemptCount = 1,
            FrontierCallDispatched = true
        });
        await db.SaveChangesAsync();

        var queue = new DocumentJobQueueService(db);
        var reclaimed = await queue.TryClaimNextJobAsync("worker-2", TimeSpan.FromMinutes(2), nowUtc: t0);

        Assert.Null(reclaimed);
    }

    [Fact]
    public async Task TryClaimNextJobAsync_Drains200QueuedJobs_WithSingleRowSqlAndFifoOrder()
    {
        using var fixture = new TestDatabase();
        var t0 = new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
        var expectedOrder = new List<DocumentProcessingJob>(200);

        await using (var seedDb = fixture.CreateContext())
        {
            var doc = new InsuranceDocument
            {
                FileName = "bulk_queue.pdf",
                Sha256Hash = "bulk-queue-hash",
                ExtractedText = PolicyText,
                Status = ProcessingStatus.Queued
            };
            seedDb.Documents.Add(doc);

            // Seed 200 eligible queued jobs in reverse timestamp order with deliberate ties every 4th job
            // to verify SQL-side ORDER BY CreatedAtUtc, Id.
            for (var i = 199; i >= 0; i--)
            {
                var job = new DocumentProcessingJob
                {
                    DocumentId = doc.Id,
                    Status = JobStatus.Queued,
                    Stage = "Queued",
                    CreatedAtUtc = t0.AddSeconds(i / 4)
                };
                seedDb.ProcessingJobs.Add(job);
                expectedOrder.Add(job);
            }

            // Seed ineligible jobs that SQL must skip: exhausted retries, Frontier-dispatched, and unexpired lease.
            seedDb.ProcessingJobs.Add(new DocumentProcessingJob
            {
                DocumentId = doc.Id,
                Status = JobStatus.Queued,
                Stage = "Queued",
                AttemptCount = 3,
                MaxAttempts = 3,
                CreatedAtUtc = t0.AddMinutes(-10)
            });
            seedDb.ProcessingJobs.Add(new DocumentProcessingJob
            {
                DocumentId = doc.Id,
                Status = JobStatus.Queued,
                Stage = "Queued",
                FrontierCallDispatched = true,
                CreatedAtUtc = t0.AddMinutes(-10)
            });
            seedDb.ProcessingJobs.Add(new DocumentProcessingJob
            {
                DocumentId = doc.Id,
                Status = JobStatus.Claimed,
                Stage = "Claimed",
                WorkerId = "active-worker",
                LeaseExpiresAtUtc = t0.AddMinutes(5),
                AttemptCount = 1,
                CreatedAtUtc = t0.AddMinutes(-10)
            });

            await seedDb.SaveChangesAsync();
        }

        var expectedIds = expectedOrder
            .OrderBy(j => j.CreatedAtUtc)
            .ThenBy(j => j.Id)
            .Select(j => j.Id)
            .ToList();

        var interceptor = new SelectSqlCaptureInterceptor();
        var claimedIds = new List<Guid>(200);
        var claimNow = t0.AddMinutes(1);

        for (var i = 0; i < 200; i++)
        {
            await using var db = fixture.CreateContext(interceptor);
            var queue = new DocumentJobQueueService(db);
            var claimed = await queue.TryClaimNextJobAsync("worker-scale", TimeSpan.FromMinutes(3), nowUtc: claimNow);
            Assert.NotNull(claimed);
            claimedIds.Add(claimed!.Id);
        }

        // 201st claim must return null because all remaining rows are ineligible.
        await using (var emptyDb = fixture.CreateContext(interceptor))
        {
            var queue = new DocumentJobQueueService(emptyDb);
            Assert.Null(await queue.TryClaimNextJobAsync("worker-scale", TimeSpan.FromMinutes(3), nowUtc: claimNow));
        }

        Assert.Equal(expectedIds, claimedIds);
        Assert.Equal(201, interceptor.SelectCommands.Count);
        Assert.All(interceptor.SelectCommands, sql =>
        {
            // One row per claim, with every eligibility rule (including the lease) evaluated in SQL.
            Assert.Contains("LIMIT", sql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("AttemptCount", sql, StringComparison.Ordinal);
            Assert.Contains("FrontierCallDispatched", sql, StringComparison.Ordinal);
            Assert.Contains("LeaseExpiresAtUtc", sql, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task EnqueueAsync_SignalsWakeupChannelImmediately_AndCoalescesBursts()
    {
        using var fixture = new TestDatabase();
        var signal = new DocumentJobQueueSignal();

        await using var db = fixture.CreateContext();
        var doc = new InsuranceDocument
        {
            FileName = "wakeup_policy.pdf",
            Sha256Hash = "wakeup-hash",
            ExtractedText = PolicyText,
            Status = ProcessingStatus.Queued
        };
        db.Documents.Add(doc);
        await db.SaveChangesAsync();

        var queue = new DocumentJobQueueService(db, signal);

        // Start waiting with the full 1500 ms fallback timeout, then enqueue and verify immediate wakeup.
        var sw = Stopwatch.StartNew();
        var waitTask = signal.WaitAsync(TimeSpan.FromMilliseconds(1500));
        await queue.EnqueueAsync(doc.Id, requestFrontierEscalation: false, overridePolicy: DataEgressPolicy.LocalOnly);
        var signaled = await waitTask;
        sw.Stop();

        Assert.True(signaled);
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(500), $"Expected immediate wakeup, took {sw.Elapsed.TotalMilliseconds:F1} ms.");

        // Burst of notifications must coalesce into a single buffered wakeup without blocking.
        for (var i = 0; i < 50; i++)
        {
            signal.Notify();
        }

        Assert.True(await signal.WaitAsync(TimeSpan.FromMilliseconds(200)));
        Assert.False(await signal.WaitAsync(TimeSpan.FromMilliseconds(50)));
    }

    [Fact]
    public async Task ExecuteClaimedJobAsync_SignalsWakeupChannel_OnLocalRetry()
    {
        using var fixture = new TestDatabase();
        var signal = new DocumentJobQueueSignal();

        await using var db = fixture.CreateContext();
        var doc = new InsuranceDocument
        {
            FileName = "retry_policy.pdf",
            Sha256Hash = "retry-hash",
            ExtractedText = PolicyText,
            Status = ProcessingStatus.Queued
        };
        db.Documents.Add(doc);
        await db.SaveChangesAsync();

        var queue = new DocumentJobQueueService(db, signal);
        await queue.EnqueueAsync(doc.Id, requestFrontierEscalation: false, overridePolicy: DataEgressPolicy.LocalOnly);

        // Drain the initial enqueue wakeup before testing retry wakeup.
        Assert.True(await signal.WaitAsync(TimeSpan.FromMilliseconds(200)));

        var claimed = await queue.TryClaimNextJobAsync("worker-retry", TimeSpan.FromMinutes(2));
        Assert.NotNull(claimed);

        var result = await queue.ExecuteClaimedJobAsync(claimed!.Id, new FailingLocalWorkflow());
        Assert.Equal(JobStatus.Queued, result.Status);
        Assert.Equal("RetryQueued", result.Stage);

        // Local retry must notify the wakeup signal so idle workers re-claim immediately.
        Assert.True(await signal.WaitAsync(TimeSpan.FromMilliseconds(200)));
    }

    private sealed class SelectSqlCaptureInterceptor : DbCommandInterceptor
    {
        public ConcurrentQueue<string> SelectCommands { get; } = new();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("SELECT", StringComparison.OrdinalIgnoreCase) &&
                command.CommandText.Contains("document_processing_jobs", StringComparison.OrdinalIgnoreCase))
            {
                SelectCommands.Enqueue(command.CommandText);
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class FailingLocalWorkflow : IInsuranceAgentWorkflow
    {
        public Task<InsuranceDocument> ProcessDocumentAsync(
            InsuranceDocument document,
            bool requestFrontierEscalation,
            DataEgressPolicy? overridePolicy = null,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Simulated transient local LLM failure.");

        public Task<FrontierEscalationResult> ExecuteApprovedFrontierEscalationAsync(
            InsuranceDocument document,
            MesLocalLlm.Core.Security.FrontierApprovalToken approval,
            DataEgressPolicy? overridePolicy = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Queue tests never escalate to the Frontier model.");
    }

    private static InsuranceDocumentWorkflow CreateWorkflow(
        MesLocalLlm.Infrastructure.Data.AppDbContext db,
        string[] replies)
    {
        var settings = new SystemSettings
        {
            Id = 1,
            LocalLlmEndpoint = "http://localhost:11434/v1",
            LocalLlmModel = "mesguard-insurance-lora",
            DefaultEgressPolicy = DataEgressPolicy.LocalOnly
        };

        return new InsuranceDocumentWorkflow(
            db,
            new FixedSettingsService(settings),
            new TurkishPiiRedactor(),
            new FakeFactory(new ScriptedClient(replies)),
            NullLogger<InsuranceDocumentWorkflow>.Instance);
    }

    private sealed class FixedSettingsService(SystemSettings s) : ISettingsService
    {
        public Task<SystemSettings> GetSettingsAsync(CancellationToken ct = default) => Task.FromResult(s);
        public Task<SystemSettings> UpdateSettingsAsync(SystemSettings u, CancellationToken ct = default) => Task.FromResult(u);
    }

    private sealed class FakeFactory(IChatClient local) : ILlmChatClientFactory
    {
        public IChatClient CreateLocalClient(SystemSettings settings) => local;
        public IChatClient CreateFrontierClient(SystemSettings settings) => throw new InvalidOperationException();
    }

    private sealed class ScriptedClient(IEnumerable<string> replies) : IChatClient
    {
        private readonly Queue<string> _q = new(replies);
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, CancellationToken ct = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, _q.Count > 0 ? _q.Dequeue() : "{}")));
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            var r = await GetResponseAsync(m, o, ct);
            yield return new ChatResponseUpdate(ChatRole.Assistant, r.Text);
        }
        public object? GetService(Type t, object? k = null) => null;
        public void Dispose() { }
    }
}
