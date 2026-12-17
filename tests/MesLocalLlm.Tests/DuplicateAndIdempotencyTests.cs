using MesLocalLlm.Core.Enums;
using MesLocalLlm.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace MesLocalLlm.Tests;

/// <summary>
/// H4 acceptance tests: parallel identical uploads yield one original and one copy even with
/// equal timestamps, deleting the original preserves duplicate history, and idempotency keys deduplicate retries.
/// </summary>
public sealed class DuplicateAndIdempotencyTests
{
    [Fact]
    public async Task ParallelUploadsOfSamePdfWithDifferentNamesAndEqualTimestamps_ProduceOneOriginalAndOneCopy()
    {
        using var fixture = new TestDatabase();
        var lockPool = new UploadLockPool();
        var sameTimestamp = new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
        const string sha = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
        byte[] pdfBytes = [0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x34];

        var task1 = Task.Run(async () =>
        {
            await using var db = fixture.CreateContext();
            var service = new DocumentUploadRegistrationService(db, lockPool);
            return await service.RegisterAsync(new DocumentUploadRegistrationRequest(
                FileName: "hasar_a.pdf",
                ContentType: "application/pdf",
                FileSizeBytes: pdfBytes.Length,
                Sha256Hash: sha,
                ExtractedText: "Police No: MSG-2026-K-884120",
                PageCount: 1,
                OcrPages: 0,
                UnreadPages: 0,
                PdfBytes: pdfBytes,
                IdempotencyKey: null,
                UploadedAtUtc: sameTimestamp));
        });

        var task2 = Task.Run(async () =>
        {
            await using var db = fixture.CreateContext();
            var service = new DocumentUploadRegistrationService(db, lockPool);
            return await service.RegisterAsync(new DocumentUploadRegistrationRequest(
                FileName: "hasar_b.pdf",
                ContentType: "application/pdf",
                FileSizeBytes: pdfBytes.Length,
                Sha256Hash: sha,
                ExtractedText: "Police No: MSG-2026-K-884120",
                PageCount: 1,
                OcrPages: 0,
                UnreadPages: 0,
                PdfBytes: pdfBytes,
                IdempotencyKey: null,
                UploadedAtUtc: sameTimestamp));
        });

        var results = await Task.WhenAll(task1, task2);

        Assert.All(results, r => Assert.False(r.IsIdempotentReplay));

        await using var verifyDb = fixture.CreateContext();
        var docs = await verifyDb.Documents.AsNoTracking().ToListAsync();
        Assert.Equal(2, docs.Count);

        var original = Assert.Single(docs, d => d.DuplicateOfId is null);
        var copy = Assert.Single(docs, d => d.DuplicateOfId is not null);

        Assert.Equal(original.Id, copy.DuplicateOfId);
        Assert.Equal(original.FileName, copy.DuplicateOfFileName);
        Assert.Equal(sameTimestamp, copy.DuplicateOfUploadedAtUtc);

        // Mark original Completed and delete it: the copy must retain its duplicate lineage.
        await using (var deleteDb = fixture.CreateContext())
        {
            await deleteDb.Documents
                .Where(d => d.Id == original.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, ProcessingStatus.Completed));

            var deletionService = new DocumentDeletionService(deleteDb);
            var deleted = await deletionService.DeleteAsync(original.Id, "admin", "Retention cleanup", "127.0.0.1");
            Assert.Equal(DocumentDeleteOutcome.Deleted, deleted);
        }

        await using var afterDeleteDb = fixture.CreateContext();
        var survivingCopy = await afterDeleteDb.Documents.AsNoTracking().SingleAsync(d => d.Id == copy.Id);
        Assert.Equal(original.Id, survivingCopy.DuplicateOfId);
        Assert.Equal(original.FileName, survivingCopy.DuplicateOfFileName);
    }

    [Fact]
    public async Task SameIdempotencyKey_ReturnsSingleDocumentWithoutCreatingDuplicate()
    {
        using var fixture = new TestDatabase();
        var lockPool = new UploadLockPool();
        const string sha = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string opKey = "upload-op-2026-12-17-001";
        byte[] pdfBytes = [0x25, 0x50, 0x44, 0x46];

        async Task<DocumentUploadRegistrationResult> SubmitAsync()
        {
            await using var db = fixture.CreateContext();
            var service = new DocumentUploadRegistrationService(db, lockPool);
            return await service.RegisterAsync(new DocumentUploadRegistrationRequest(
                FileName: "policy.pdf",
                ContentType: "application/pdf",
                FileSizeBytes: pdfBytes.Length,
                Sha256Hash: sha,
                ExtractedText: "Police No: MSG-2026-K-884120",
                PageCount: 1,
                OcrPages: 0,
                UnreadPages: 0,
                PdfBytes: pdfBytes,
                IdempotencyKey: opKey));
        }

        var results = await Task.WhenAll(SubmitAsync(), SubmitAsync());

        Assert.Equal(results[0].Document.Id, results[1].Document.Id);
        Assert.Single(results, r => !r.IsIdempotentReplay);
        Assert.Single(results, r => r.IsIdempotentReplay);

        await using var verifyDb = fixture.CreateContext();
        var stored = await verifyDb.Documents.AsNoTracking().ToListAsync();
        var single = Assert.Single(stored);
        Assert.Null(single.DuplicateOfId);
        Assert.Equal(opKey, single.IdempotencyKey);
    }
}
