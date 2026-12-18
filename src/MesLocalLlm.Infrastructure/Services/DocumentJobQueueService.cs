using MesLocalLlm.Core;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MesLocalLlm.Infrastructure.Services;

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
public sealed class DocumentJobQueueService(AppDbContext db) : IDocumentJobQueueService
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
        return job;
    }

    public async Task<DocumentProcessingJob?> TryClaimNextJobAsync(
        string workerId,
        TimeSpan leaseDuration,
        DateTimeOffset? nowUtc = null,
        CancellationToken cancellationToken = default)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;

        await ClaimGate.WaitAsync(cancellationToken);
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

            // Load active candidates and filter in memory for portable DateTimeOffset lease checks (PostgreSQL + SQLite).
            var candidates = await db.ProcessingJobs
                .Where(j => j.Status == JobStatus.Queued || j.Status == JobStatus.Claimed)
                .ToListAsync(cancellationToken);

            var next = candidates
                .Where(j =>
                    j.AttemptCount < j.MaxAttempts &&
                    !j.FrontierCallDispatched &&
                    (j.Status == JobStatus.Queued ||
                     (j.Status == JobStatus.Claimed && j.LeaseExpiresAtUtc is not null && j.LeaseExpiresAtUtc < now)))
                .OrderBy(j => j.CreatedAtUtc)
                .ThenBy(j => j.Id)
                .FirstOrDefault();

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
            ClaimGate.Release();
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

        try
        {
            var processed = await workflow.ProcessDocumentAsync(
                doc,
                requestFrontierEscalation: false,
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
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return job;
    }
}
