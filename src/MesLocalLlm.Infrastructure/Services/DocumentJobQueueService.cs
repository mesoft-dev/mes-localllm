using System.Threading.Channels;
using MesLocalLlm.Core;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MesLocalLlm.Infrastructure.Services;

public interface IDocumentJobQueueSignal
{
    void Notify();
    Task<bool> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken = default);
}

/// <summary>
/// Single-slot coalescing wakeup signal backed by a bounded channel so bursts of enqueues
/// wake idle workers immediately without unbounded memory growth.
/// </summary>
public sealed class DocumentJobQueueSignal : IDocumentJobQueueSignal
{
    private readonly Channel<bool> _channel = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = false,
            SingleWriter = false
        });

    public void Notify() => _channel.Writer.TryWrite(true);

    public async Task<bool> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_channel.Reader.TryRead(out _))
        {
            return true;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        try
        {
            await _channel.Reader.ReadAsync(timeoutCts.Token);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }
}

public interface IDocumentJobQueueService
{
    Task<DocumentProcessingJob> EnqueueAsync(
        Guid documentId,
        bool requestFrontierEscalation,
        DataEgressPolicy? overridePolicy,
        CancellationToken cancellationToken = default);

    Task<DocumentProcessingJob?> TryClaimNextJobAsync(
        string workerId,
        TimeSpan leaseDuration,
        DateTimeOffset? nowUtc = null,
        CancellationToken cancellationToken = default);

    Task<DocumentProcessingJob> ExecuteClaimedJobAsync(
        Guid jobId,
        IInsuranceAgentWorkflow workflow,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Persistent lease-based job queue for document processing (T1).
/// Reclaims expired leases on worker restart while guaranteeing single-result idempotency
/// and refusing to auto-retry jobs that already dispatched an external Frontier call (G4).
/// </summary>
public sealed class DocumentJobQueueService(
    AppDbContext db,
    IDocumentJobQueueSignal? signal = null) : IDocumentJobQueueService
{
    private static readonly SemaphoreSlim ClaimGate = new(1, 1);

    public async Task<DocumentProcessingJob> EnqueueAsync(
        Guid documentId,
        bool requestFrontierEscalation,
        DataEgressPolicy? overridePolicy,
        CancellationToken cancellationToken = default)
    {
        var job = new DocumentProcessingJob
        {
            DocumentId = documentId,
            RequestFrontierEscalation = requestFrontierEscalation,
            OverridePolicy = overridePolicy,
            Status = JobStatus.Queued,
            Stage = "Queued",
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        db.ProcessingJobs.Add(job);
        await db.SaveChangesAsync(cancellationToken);
        signal?.Notify();
        return job;
    }

    public async Task<DocumentProcessingJob?> TryClaimNextJobAsync(
        string workerId,
        TimeSpan leaseDuration,
        DateTimeOffset? nowUtc = null,
        CancellationToken cancellationToken = default)
    {
        var now = (nowUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var isPostgres = db.Database.IsNpgsql();

        if (!isPostgres)
        {
            await ClaimGate.WaitAsync(cancellationToken);
        }

        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

            var queuedStatus = nameof(JobStatus.Queued);
            var claimedStatus = nameof(JobStatus.Claimed);

            var rows = isPostgres
                ? await db.ProcessingJobs
                    .FromSqlInterpolated($"""
                        SELECT *
                        FROM document_processing_jobs
                        WHERE "AttemptCount" < "MaxAttempts"
                          AND "FrontierCallDispatched" = FALSE
                          AND (
                              "Status" = {queuedStatus}
                              OR ("Status" = {claimedStatus} AND "LeaseExpiresAtUtc" IS NOT NULL AND "LeaseExpiresAtUtc" < {now})
                          )
                        ORDER BY "CreatedAtUtc", "Id"
                        LIMIT 1
                        FOR UPDATE SKIP LOCKED
                        """)
                    .ToListAsync(cancellationToken)
                : await db.ProcessingJobs
                    .FromSqlInterpolated($"""
                        SELECT *
                        FROM document_processing_jobs
                        WHERE "AttemptCount" < "MaxAttempts"
                          AND "FrontierCallDispatched" = 0
                          AND (
                              "Status" = {queuedStatus}
                              OR ("Status" = {claimedStatus} AND "LeaseExpiresAtUtc" IS NOT NULL AND julianday("LeaseExpiresAtUtc") < julianday({now}))
                          )
                        ORDER BY julianday("CreatedAtUtc"), "CreatedAtUtc", "Id"
                        LIMIT 1
                        """)
                    .ToListAsync(cancellationToken);

            var next = rows.FirstOrDefault();
            if (next is null)
            {
                return null;
            }

            next.Status = JobStatus.Claimed;
            next.Stage = "Claimed";
            next.WorkerId = GovernanceRules.Truncate(workerId, 100);
            next.LeaseExpiresAtUtc = now.Add(leaseDuration);
            next.AttemptCount++;

            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return next;
        }
        finally
        {
            if (!isPostgres)
            {
                ClaimGate.Release();
            }
        }
    }

    public async Task<DocumentProcessingJob> ExecuteClaimedJobAsync(
        Guid jobId,
        IInsuranceAgentWorkflow workflow,
        CancellationToken cancellationToken = default)
    {
        var job = await db.ProcessingJobs.FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken)
            ?? throw new KeyNotFoundException($"Job '{jobId}' was not found.");

        var doc = await db.Documents
            .Include(d => d.AgentSteps)
            .FirstOrDefaultAsync(d => d.Id == job.DocumentId, cancellationToken);

        if (doc is null)
        {
            job.Status = JobStatus.Failed;
            job.Stage = "Failed";
            job.LastError = "Target document no longer exists.";
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            return job;
        }

        // Idempotent guard: if an earlier worker already completed the document before crashing,
        // mark the job completed without duplicating agent steps or calling the LLM again.
        if (doc.Status == ProcessingStatus.Completed)
        {
            job.Status = JobStatus.Completed;
            job.Stage = "Completed";
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            job.LeaseExpiresAtUtc = null;
            await db.SaveChangesAsync(cancellationToken);
            return job;
        }

        // G4 guard: if an external Frontier call was already dispatched before crash, never auto-retry!
        if (doc.DataLeftNetwork || job.FrontierCallDispatched)
        {
            job.FrontierCallDispatched = true;
            job.Status = JobStatus.Failed;
            job.Stage = "UncertainExternalCall";
            job.LastError = "An external model call was already dispatched before interruption; automatic retry is blocked by G4 policy.";
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            job.LeaseExpiresAtUtc = null;
            await db.SaveChangesAsync(cancellationToken);
            return job;
        }

        // Clean any incomplete local draft steps from a crashed previous attempt so final steps exist once.
        if (doc.AgentSteps.Count > 0)
        {
            db.AgentSteps.RemoveRange(doc.AgentSteps);
            doc.AgentSteps.Clear();
        }

        job.Stage = "LocalAnalysis";
        await db.SaveChangesAsync(cancellationToken);

        var requeuedForRetry = false;
        try
        {
            var processed = await workflow.ProcessDocumentAsync(
                doc,
                job.RequestFrontierEscalation,
                job.OverridePolicy,
                cancellationToken);

            job.FrontierCallDispatched = processed.DataLeftNetwork;
            job.Status = processed.Status == ProcessingStatus.Completed ? JobStatus.Completed : JobStatus.Failed;
            job.Stage = processed.Status == ProcessingStatus.Completed ? "Completed" : "Failed";
            job.LastError = processed.Status == ProcessingStatus.Failed ? GovernanceRules.Truncate(processed.Summary, 1000) : null;
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            job.LeaseExpiresAtUtc = null;
        }
        catch (Exception ex)
        {
            job.FrontierCallDispatched = doc.DataLeftNetwork;
            job.LastError = GovernanceRules.Truncate(ex.Message, 1000);
            if (job.FrontierCallDispatched || job.AttemptCount >= job.MaxAttempts)
            {
                job.Status = JobStatus.Failed;
                job.Stage = "Failed";
                job.CompletedAtUtc = DateTimeOffset.UtcNow;
                job.LeaseExpiresAtUtc = null;
            }
            else
            {
                // Release back to queue for retry on local failure.
                job.Status = JobStatus.Queued;
                job.Stage = "RetryQueued";
                job.LeaseExpiresAtUtc = null;
                requeuedForRetry = true;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        if (requeuedForRetry)
        {
            signal?.Notify();
        }

        return job;
    }
}
