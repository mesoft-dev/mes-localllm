using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using MesLocalLlm.Core;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MesLocalLlm.Infrastructure.Services;

public sealed record DocumentUploadRegistrationRequest(
    string FileName,
    string ContentType,
    long FileSizeBytes,
    string Sha256Hash,
    string ExtractedText,
    int PageCount,
    int OcrPages,
    int UnreadPages,
    byte[] PdfBytes,
    string? IdempotencyKey,
    string TeamId,
    string? UploadedBy = null,
    DateTimeOffset? UploadedAtUtc = null);

public sealed record DocumentUploadRegistrationResult(
    InsuranceDocument Document,
    bool IsIdempotentReplay);

public interface IDocumentUploadRegistrationService
{
    Task<DocumentUploadRegistrationResult> RegisterAsync(
        DocumentUploadRegistrationRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Serializes uploads per team and content hash (and idempotency key) so parallel identical uploads
/// deterministically produce one canonical original per team and persistent DuplicateOfId links on copies.
/// </summary>
public sealed class DocumentUploadRegistrationService(
    AppDbContext db,
    UploadLockPool lockPool) : IDocumentUploadRegistrationService
{
    public async Task<DocumentUploadRegistrationResult> RegisterAsync(
        DocumentUploadRegistrationRequest request,
        CancellationToken cancellationToken = default)
    {
        var teamId = string.IsNullOrWhiteSpace(request.TeamId)
            ? "default"
            : GovernanceRules.Truncate(request.TeamId.Trim(), 64)!;
        var uploadedBy = string.IsNullOrWhiteSpace(request.UploadedBy)
            ? null
            : GovernanceRules.Truncate(request.UploadedBy.Trim(), 64);
        var normalizedKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? null
            : GovernanceRules.Truncate(request.IdempotencyKey.Trim(), 128);

        // Always lock in canonical order so concurrent requests with mixed keys cannot deadlock.
        var lockKeys = new SortedSet<string>(StringComparer.Ordinal) { $"team:{teamId}:sha256:{request.Sha256Hash}" };
        if (normalizedKey is not null)
        {
            lockKeys.Add($"team:{teamId}:idem:{normalizedKey}");
        }

        var acquired = new List<SemaphoreSlim>(lockKeys.Count);
        try
        {
            foreach (var key in lockKeys)
            {
                var sem = lockPool.GetLock(key);
                await sem.WaitAsync(cancellationToken);
                acquired.Add(sem);
            }

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            // On PostgreSQL, also acquire transaction-scoped advisory locks across processes/nodes.
            if (db.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
            {
                foreach (var key in lockKeys)
                {
                    var advisoryKey = ComputeAdvisoryLockKey(key);
                    await db.Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT pg_advisory_xact_lock({advisoryKey})",
                        cancellationToken);
                }
            }

            if (normalizedKey is not null)
            {
                var existing = await db.Documents
                    .AsNoTracking()
                    .FirstOrDefaultAsync(d => d.TeamId == teamId && d.IdempotencyKey == normalizedKey, cancellationToken);
                if (existing is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                    return new DocumentUploadRegistrationResult(existing, IsIdempotentReplay: true);
                }
            }

            // Single canonical rule: find the first non-failed original with the same SHA-256 hash in the same team.
            // One indexed lookup by Sha256Hash filtered by TeamId, deterministically ordered by UploadedAtUtc then Id.
            var sameHashDocs = await db.Documents
                .AsNoTracking()
                .Where(d => d.TeamId == teamId && d.Sha256Hash == request.Sha256Hash && d.Status != ProcessingStatus.Failed)
                .Select(d => new
                {
                    d.Id,
                    d.FileName,
                    d.UploadedAtUtc,
                    d.DuplicateOfId,
                    d.DuplicateOfFileName,
                    d.DuplicateOfUploadedAtUtc
                })
                .ToListAsync(cancellationToken);

            var canonicalOriginal = sameHashDocs
                .Where(d => d.DuplicateOfId == null)
                .OrderBy(d => d.UploadedAtUtc)
                .ThenBy(d => d.Id)
                .FirstOrDefault();

            Guid? duplicateOfId = null;
            string? duplicateOfFileName = null;
            DateTimeOffset? duplicateOfUploadedAtUtc = null;

            if (canonicalOriginal is not null)
            {
                duplicateOfId = canonicalOriginal.Id;
                duplicateOfFileName = GovernanceRules.TruncateFileName(canonicalOriginal.FileName, 260);
                duplicateOfUploadedAtUtc = canonicalOriginal.UploadedAtUtc;
            }
            else if (sameHashDocs.Count > 0)
            {
                // Original was deleted while a non-failed copy still exists: preserve original lineage.
                var earliestCopy = sameHashDocs
                    .OrderBy(d => d.UploadedAtUtc)
                    .ThenBy(d => d.Id)
                    .First();
                duplicateOfId = earliestCopy.DuplicateOfId ?? earliestCopy.Id;
                duplicateOfFileName = GovernanceRules.TruncateFileName(earliestCopy.DuplicateOfFileName ?? earliestCopy.FileName, 260);
                duplicateOfUploadedAtUtc = earliestCopy.DuplicateOfUploadedAtUtc ?? earliestCopy.UploadedAtUtc;
            }

            var doc = new InsuranceDocument
            {
                FileName = GovernanceRules.TruncateFileName(request.FileName, 260),
                ContentType = GovernanceRules.Truncate(request.ContentType, 120) ?? "application/pdf",
                FileSizeBytes = request.FileSizeBytes,
                Sha256Hash = request.Sha256Hash,
                ExtractedText = request.ExtractedText,
                PageCount = request.PageCount,
                OcrPages = request.OcrPages,
                UnreadPages = request.UnreadPages,
                Status = ProcessingStatus.Queued,
                TeamId = teamId,
                UploadedBy = uploadedBy,
                UploadedAtUtc = request.UploadedAtUtc ?? DateTimeOffset.UtcNow,
                IdempotencyKey = normalizedKey,
                DuplicateOfId = duplicateOfId,
                DuplicateOfFileName = duplicateOfFileName,
                DuplicateOfUploadedAtUtc = duplicateOfUploadedAtUtc
            };

            db.Documents.Add(doc);
            db.DocumentFiles.Add(new DocumentFile { DocumentId = doc.Id, Content = request.PdfBytes });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new DocumentUploadRegistrationResult(doc, IsIdempotentReplay: false);
        }
        finally
        {
            for (var i = acquired.Count - 1; i >= 0; i--)
            {
                acquired[i].Release();
            }
        }
    }

    private static long ComputeAdvisoryLockKey(string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return BitConverter.ToInt64(hash, 0);
    }
}

public sealed class UploadLockPool
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    public SemaphoreSlim GetLock(string key) => _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
}
