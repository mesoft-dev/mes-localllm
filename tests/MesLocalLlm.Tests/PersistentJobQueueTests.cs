using MesLocalLlm.Agents.Clients;
using MesLocalLlm.Agents.Workflows;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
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
