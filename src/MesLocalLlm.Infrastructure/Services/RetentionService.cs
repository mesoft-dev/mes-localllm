using System.Text.Json;
using MesLocalLlm.Core;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MesLocalLlm.Infrastructure.Services;

public sealed record RetentionRunReport(
    bool DryRun,
    DateTimeOffset AsOfUtc,
    int SkippedLegalHoldCount,
    int ExpiredPdfsCount,
    int ExpiredExtractedTextsCount,
    int ExpiredAgentStepsCount,
    int ExpiredAuditLogsCount,
    int BackupRetentionDays);

public sealed record TombstoneReplayReport(
    int TombstonesChecked,
    int DocumentsReDeleted,
    int PdfsReDeleted);

public interface IRetentionService
{
    Task<RetentionPolicy> GetPolicyAsync(CancellationToken cancellationToken = default);
    Task<RetentionPolicy> UpdatePolicyAsync(RetentionPolicy updated, string actor, CancellationToken cancellationToken = default);
    Task<bool> SetLegalHoldAsync(Guid documentId, bool hold, string? reason, string actor, CancellationToken cancellationToken = default);
    Task<RetentionRunReport> RunAsync(string actor, bool dryRun, DateTimeOffset? asOfUtc = null, CancellationToken cancellationToken = default);
    Task<TombstoneReplayReport> ReplayTombstonesAsync(string actor, CancellationToken cancellationToken = default);
}

/// <summary>
/// Manages per-artifact retention schedules, legal holds, dry-run previews,
/// and deletion tombstone replay for backup-restore drills (G3).
/// </summary>
public sealed class RetentionService(AppDbContext db) : IRetentionService
{
    public async Task<RetentionPolicy> GetPolicyAsync(CancellationToken cancellationToken = default)
    {
        var policy = await db.RetentionPolicies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == 1, cancellationToken);
        if (policy is not null)
        {
            return policy;
        }

        var defaults = new RetentionPolicy { Id = 1, UpdatedAtUtc = DateTimeOffset.UtcNow };
        db.RetentionPolicies.Add(defaults);
        await db.SaveChangesAsync(cancellationToken);
        return defaults;
    }

    public async Task<RetentionPolicy> UpdatePolicyAsync(RetentionPolicy updated, string actor, CancellationToken cancellationToken = default)
    {
        if (updated.PdfRetentionDays < 1 || updated.ExtractedTextRetentionDays < 1 ||
            updated.AgentOutputRetentionDays < 1 || updated.AuditLogRetentionDays < 1 ||
            updated.BackupRetentionDays < 1)
        {
            throw new ArgumentException("All retention periods must be at least 1 day.");
        }

        var existing = await db.RetentionPolicies.FirstOrDefaultAsync(p => p.Id == 1, cancellationToken);
        if (existing is null)
        {
            updated.Id = 1;
            updated.UpdatedBy = GovernanceRules.Truncate(actor, 64);
            updated.UpdatedAtUtc = DateTimeOffset.UtcNow;
            db.RetentionPolicies.Add(updated);
            existing = updated;
        }
        else
        {
            existing.PdfRetentionDays = updated.PdfRetentionDays;
            existing.ExtractedTextRetentionDays = updated.ExtractedTextRetentionDays;
            existing.AgentOutputRetentionDays = updated.AgentOutputRetentionDays;
            existing.AuditLogRetentionDays = updated.AuditLogRetentionDays;
            existing.BackupRetentionDays = updated.BackupRetentionDays;
            existing.UpdatedBy = GovernanceRules.Truncate(actor, 64);
            existing.UpdatedAtUtc = DateTimeOffset.UtcNow;
        }

        db.AuditLogs.Add(new AuditLog
        {
            EventType = "RetentionPolicyUpdated",
            Severity = "Info",
            Actor = GovernanceRules.Truncate(actor, 64),
            Message = $"Updated retention policy (PDF={existing.PdfRetentionDays}d, Text={existing.ExtractedTextRetentionDays}d, Agent={existing.AgentOutputRetentionDays}d, Audit={existing.AuditLogRetentionDays}d, Backup={existing.BackupRetentionDays}d).",
            DataLeftNetwork = false,
            MetadataJson = JsonSerializer.Serialize(existing),
            CreatedAtUtc = DateTimeOffset.UtcNow
        });

        await db.SaveChangesAsync(cancellationToken);
        return existing;
    }

    public async Task<bool> SetLegalHoldAsync(
        Guid documentId,
        bool hold,
        string? reason,
        string actor,
        CancellationToken cancellationToken = default)
    {
        var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == documentId, cancellationToken);
        if (doc is null)
        {
            return false;
        }

        doc.LegalHold = hold;
        doc.LegalHoldReason = hold ? GovernanceRules.Truncate(reason?.Trim(), 500) : null;
        doc.LegalHoldBy = hold ? GovernanceRules.Truncate(actor, 64) : null;
        doc.LegalHoldAtUtc = hold ? DateTimeOffset.UtcNow : null;

        db.AuditLogs.Add(new AuditLog
        {
            DocumentId = documentId,
            EventType = hold ? "LegalHoldPlaced" : "LegalHoldReleased",
            Severity = "Warning",
            Actor = GovernanceRules.Truncate(actor, 64),
            Message = hold
                ? $"'{actor}' placed a legal hold on '{doc.FileName}'. Reason: {doc.LegalHoldReason ?? "not specified"}"
                : $"'{actor}' released legal hold on '{doc.FileName}'.",
            DataLeftNetwork = false,
            MetadataJson = JsonSerializer.Serialize(new { documentId, hold, reason = doc.LegalHoldReason }),
            CreatedAtUtc = DateTimeOffset.UtcNow
        });

        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<RetentionRunReport> RunAsync(
        string actor,
        bool dryRun,
        DateTimeOffset? asOfUtc = null,
        CancellationToken cancellationToken = default)
    {
        var now = asOfUtc ?? DateTimeOffset.UtcNow;
        var policy = await GetPolicyAsync(cancellationToken);

        var pdfCutoff = now.AddDays(-policy.PdfRetentionDays);
        var textCutoff = now.AddDays(-policy.ExtractedTextRetentionDays);
        var agentCutoff = now.AddDays(-policy.AgentOutputRetentionDays);
        var auditCutoff = now.AddDays(-policy.AuditLogRetentionDays);

        // Load minimal metadata for evaluation so DateTimeOffset comparisons work cleanly on both PostgreSQL & SQLite.
        var allDocs = await db.Documents
            .AsNoTracking()
            .Select(d => new
            {
                d.Id,
                d.Sha256Hash,
                d.UploadedAtUtc,
                d.LegalHold,
                HasText = d.ExtractedText != ""
            })
            .ToListAsync(cancellationToken);

        var heldIds = allDocs.Where(d => d.LegalHold).Select(d => d.Id).ToHashSet();
        var eligibleDocs = allDocs.Where(d => !d.LegalHold).ToList();

        var existingFileIds = (await db.DocumentFiles.AsNoTracking().Select(f => f.DocumentId).ToListAsync(cancellationToken)).ToHashSet();

        var expiredPdfDocs = eligibleDocs
            .Where(d => d.UploadedAtUtc < pdfCutoff && existingFileIds.Contains(d.Id))
            .ToList();

        var expiredTextDocIds = eligibleDocs
            .Where(d => d.UploadedAtUtc < textCutoff && d.HasText)
            .Select(d => d.Id)
            .ToList();

        var expiredAgentStepIds = (await db.AgentSteps
                .AsNoTracking()
                .Select(s => new { s.Id, s.InsuranceDocumentId, s.ExecutedAtUtc })
                .ToListAsync(cancellationToken))
            .Where(s => !heldIds.Contains(s.InsuranceDocumentId) && s.ExecutedAtUtc < agentCutoff)
            .Select(s => s.Id)
            .ToList();

        var expiredAuditLogIds = (await db.AuditLogs
                .AsNoTracking()
                .Select(a => new { a.Id, a.CreatedAtUtc })
                .ToListAsync(cancellationToken))
            .Where(a => a.CreatedAtUtc < auditCutoff)
            .Select(a => a.Id)
            .ToList();

        var skippedHeldCount = allDocs.Count(d => d.LegalHold && (d.UploadedAtUtc < pdfCutoff || d.UploadedAtUtc < textCutoff));

        if (dryRun)
        {
            return new RetentionRunReport(
                DryRun: true,
                AsOfUtc: now,
                SkippedLegalHoldCount: skippedHeldCount,
                ExpiredPdfsCount: expiredPdfDocs.Count,
                ExpiredExtractedTextsCount: expiredTextDocIds.Count,
                ExpiredAgentStepsCount: expiredAgentStepIds.Count,
                ExpiredAuditLogsCount: expiredAuditLogIds.Count,
                BackupRetentionDays: policy.BackupRetentionDays);
        }

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

        var actualDeletedPdfs = 0;
        var actualPurgedTexts = 0;
        var actualDeletedSteps = 0;
        var actualDeletedAuditLogs = 0;

        if (expiredPdfDocs.Count > 0)
        {
            var pdfIds = expiredPdfDocs.Select(d => d.Id).ToList();
            actualDeletedPdfs = await db.DocumentFiles
                .Where(f => pdfIds.Contains(f.DocumentId) &&
                            !db.Documents.Any(d => d.Id == f.DocumentId && d.LegalHold))
                .ExecuteDeleteAsync(cancellationToken);

            var remainingPdfIds = actualDeletedPdfs == expiredPdfDocs.Count
                ? new HashSet<Guid>()
                : (await db.DocumentFiles
                    .AsNoTracking()
                    .Where(f => pdfIds.Contains(f.DocumentId))
                    .Select(f => f.DocumentId)
                    .ToListAsync(cancellationToken))
                .ToHashSet();

            foreach (var d in expiredPdfDocs.Where(d => !remainingPdfIds.Contains(d.Id)))
            {
                db.DeletionTombstones.Add(new DeletionTombstone
                {
                    DocumentId = d.Id,
                    Sha256Hash = d.Sha256Hash,
                    Scope = "PdfOnly",
                    Actor = GovernanceRules.Truncate(actor, 64)!,
                    Reason = $"Retention policy expired ({policy.PdfRetentionDays}d)",
                    DeletedAtUtc = now
                });
            }
        }

        if (expiredTextDocIds.Count > 0)
        {
            actualPurgedTexts = await db.Documents
                .Where(d => expiredTextDocIds.Contains(d.Id) && !d.LegalHold)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.ExtractedText, string.Empty), cancellationToken);
        }

        if (expiredAgentStepIds.Count > 0)
        {
            actualDeletedSteps = await db.AgentSteps
                .Where(s => expiredAgentStepIds.Contains(s.Id) &&
                            !db.Documents.Any(d => d.Id == s.InsuranceDocumentId && d.LegalHold))
                .ExecuteDeleteAsync(cancellationToken);
        }

        if (expiredAuditLogIds.Count > 0)
        {
            actualDeletedAuditLogs = await db.AuditLogs
                .Where(a => expiredAuditLogIds.Contains(a.Id))
                .ExecuteDeleteAsync(cancellationToken);
        }

        var report = new RetentionRunReport(
            DryRun: false,
            AsOfUtc: now,
            SkippedLegalHoldCount: skippedHeldCount,
            ExpiredPdfsCount: actualDeletedPdfs,
            ExpiredExtractedTextsCount: actualPurgedTexts,
            ExpiredAgentStepsCount: actualDeletedSteps,
            ExpiredAuditLogsCount: actualDeletedAuditLogs,
            BackupRetentionDays: policy.BackupRetentionDays);

        db.AuditLogs.Add(new AuditLog
        {
            EventType = "RetentionExecuted",
            Severity = "Warning",
            Actor = GovernanceRules.Truncate(actor, 64),
            Message = $"Retention purge completed: PDFs={report.ExpiredPdfsCount}, Texts={report.ExpiredExtractedTextsCount}, Steps={report.ExpiredAgentStepsCount}, Logs={report.ExpiredAuditLogsCount}, HeldSkipped={report.SkippedLegalHoldCount}.",
            DataLeftNetwork = false,
            MetadataJson = JsonSerializer.Serialize(report),
            CreatedAtUtc = DateTimeOffset.UtcNow
        });

        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);

        return report;
    }

    public async Task<TombstoneReplayReport> ReplayTombstonesAsync(string actor, CancellationToken cancellationToken = default)
    {
        var tombstones = await db.DeletionTombstones.AsNoTracking().ToListAsync(cancellationToken);
        var docsDeleted = 0;
        var pdfsDeleted = 0;

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

        var fullDocIds = tombstones
            .Where(t => string.Equals(t.Scope, "Document", StringComparison.OrdinalIgnoreCase))
            .Select(t => t.DocumentId)
            .Distinct()
            .ToList();

        var pdfOnlyIds = tombstones
            .Where(t => string.Equals(t.Scope, "PdfOnly", StringComparison.OrdinalIgnoreCase))
            .Select(t => t.DocumentId)
            .Distinct()
            .ToList();

        if (fullDocIds.Count > 0)
        {
            docsDeleted = await db.Documents
                .Where(d => fullDocIds.Contains(d.Id) && !d.LegalHold)
                .ExecuteDeleteAsync(cancellationToken);
        }

        if (pdfOnlyIds.Count > 0)
        {
            pdfsDeleted = await db.DocumentFiles
                .Where(f => pdfOnlyIds.Contains(f.DocumentId) &&
                            !db.Documents.Any(d => d.Id == f.DocumentId && d.LegalHold))
                .ExecuteDeleteAsync(cancellationToken);
        }

        db.AuditLogs.Add(new AuditLog
        {
            EventType = "TombstonesReplayed",
            Severity = "Warning",
            Actor = GovernanceRules.Truncate(actor, 64),
            Message = $"Replayed {tombstones.Count} deletion tombstone(s) after restore drill: re-deleted {docsDeleted} document(s) and {pdfsDeleted} PDF(s).",
            DataLeftNetwork = false,
            MetadataJson = JsonSerializer.Serialize(new { checkedCount = tombstones.Count, docsDeleted, pdfsDeleted }),
            CreatedAtUtc = DateTimeOffset.UtcNow
        });

        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);

        return new TombstoneReplayReport(tombstones.Count, docsDeleted, pdfsDeleted);
    }
}
