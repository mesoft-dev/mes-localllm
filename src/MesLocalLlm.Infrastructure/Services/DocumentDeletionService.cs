using System.Text.Json;
using MesLocalLlm.Core;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MesLocalLlm.Infrastructure.Services;

public enum DocumentDeleteOutcome
{
    Deleted = 0,
    NotFound = 1,
    InProgress = 2
}

public interface IDocumentDeletionService
{
    Task<DocumentDeleteOutcome> DeleteAsync(
        Guid documentId,
        string actor,
        string? reason,
        string? remoteIp,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Deletes a document (with cascading PDF and agent steps) and writes the permanent
/// deletion audit event inside a single database transaction.
/// </summary>
public sealed class DocumentDeletionService(AppDbContext db) : IDocumentDeletionService
{
    public async Task<DocumentDeleteOutcome> DeleteAsync(
        Guid documentId,
        string actor,
        string? reason,
        string? remoteIp,
        CancellationToken cancellationToken = default)
    {
        var normalizedReason = string.IsNullOrWhiteSpace(reason)
            ? null
            : GovernanceRules.Truncate(reason.Trim(), 300);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var doc = await db.Documents
            .AsNoTracking()
            .Where(d => d.Id == documentId)
            .Select(d => new { d.Id, d.FileName, d.Sha256Hash, d.Status })
            .FirstOrDefaultAsync(cancellationToken);

        if (doc is null)
        {
            return DocumentDeleteOutcome.NotFound;
        }

        if (doc.Status is ProcessingStatus.Queued or ProcessingStatus.Processing)
        {
            return DocumentDeleteOutcome.InProgress;
        }

        // Guard status in the DELETE itself so concurrent state changes or duplicate DELETEs
        // can never emit a success audit event unless exactly one row was deleted.
        var affectedRows = await db.Documents
            .Where(d => d.Id == documentId &&
                        d.Status != ProcessingStatus.Queued &&
                        d.Status != ProcessingStatus.Processing)
            .ExecuteDeleteAsync(cancellationToken);

        if (affectedRows != 1)
        {
            var stillProcessing = await db.Documents
                .AsNoTracking()
                .AnyAsync(d => d.Id == documentId, cancellationToken);

            return stillProcessing ? DocumentDeleteOutcome.InProgress : DocumentDeleteOutcome.NotFound;
        }

        var deletedAtUtc = DateTimeOffset.UtcNow;
        var message = normalizedReason is null
            ? $"'{actor}' deleted '{doc.FileName}'."
            : $"'{actor}' deleted '{doc.FileName}'. Reason: {normalizedReason}";

        // Record only identity, actor, timestamp and reason; never copy deleted document content.
        var metadata = new
        {
            documentId,
            fileName = doc.FileName,
            sha256Hash = doc.Sha256Hash,
            actor,
            deletedAtUtc,
            reason = normalizedReason,
            ip = remoteIp
        };

        db.DeletionTombstones.Add(new DeletionTombstone
        {
            DocumentId = documentId,
            Sha256Hash = doc.Sha256Hash,
            Scope = "Document",
            Actor = GovernanceRules.Truncate(actor, 64)!,
            Reason = normalizedReason,
            DeletedAtUtc = deletedAtUtc
        });

        db.AuditLogs.Add(new AuditLog
        {
            DocumentId = documentId,
            EventType = "DocumentDeleted",
            Severity = "Warning",
            Actor = GovernanceRules.Truncate(actor, 64),
            Message = GovernanceRules.Truncate(message, 1000)!,
            DataLeftNetwork = false,
            MetadataJson = JsonSerializer.Serialize(metadata),
            CreatedAtUtc = deletedAtUtc
        });

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return DocumentDeleteOutcome.Deleted;
    }
}
