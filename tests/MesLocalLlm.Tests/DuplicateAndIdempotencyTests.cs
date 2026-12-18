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
                TeamId: "team-a",
                UploadedBy: "alice",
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
                TeamId: "team-a",
                UploadedBy: "alice",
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
                IdempotencyKey: opKey,
                TeamId: "team-a",
                UploadedBy: "alice"));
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
        Assert.Equal("team-a", single.TeamId);
        Assert.Equal("alice", single.UploadedBy);
    }

    [Fact]
    public async Task SameIdempotencyKeyAcrossDifferentTeams_CreatesIsolatedDocumentsWithoutReplay()
    {
        using var fixture = new TestDatabase();
        var lockPool = new UploadLockPool();
        const string opKey = "batch-001";
        byte[] pdfA = [0x25, 0x50, 0x44, 0x46, 0x2D, 0x31];
        byte[] pdfB = [0x25, 0x50, 0x44, 0x46, 0x2D, 0x32];

        await using var dbA = fixture.CreateContext();
        var serviceA = new DocumentUploadRegistrationService(dbA, lockPool);
        var resA = await serviceA.RegisterAsync(new DocumentUploadRegistrationRequest(
            FileName: "team-a-secret-claim.pdf",
            ContentType: "application/pdf",
            FileSizeBytes: pdfA.Length,
            Sha256Hash: "1111111111111111111111111111111111111111111111111111111111111111",
            ExtractedText: "Team A secret claim",
            PageCount: 1,
            OcrPages: 0,
            UnreadPages: 0,
            PdfBytes: pdfA,
            IdempotencyKey: opKey,
            TeamId: "team-a",
            UploadedBy: "alice"));

        await using var dbB = fixture.CreateContext();
        var serviceB = new DocumentUploadRegistrationService(dbB, lockPool);
        var resB = await serviceB.RegisterAsync(new DocumentUploadRegistrationRequest(
            FileName: "team-b-dummy.pdf",
            ContentType: "application/pdf",
            FileSizeBytes: pdfB.Length,
            Sha256Hash: "2222222222222222222222222222222222222222222222222222222222222222",
            ExtractedText: "Team B document",
            PageCount: 1,
            OcrPages: 0,
            UnreadPages: 0,
            PdfBytes: pdfB,
            IdempotencyKey: opKey,
            TeamId: "team-b",
            UploadedBy: "bob"));

        Assert.False(resA.IsIdempotentReplay);
        Assert.False(resB.IsIdempotentReplay);
        Assert.NotEqual(resA.Document.Id, resB.Document.Id);
        Assert.Equal("team-a", resA.Document.TeamId);
        Assert.Equal("alice", resA.Document.UploadedBy);
        Assert.Equal("team-b", resB.Document.TeamId);
        Assert.Equal("bob", resB.Document.UploadedBy);

        // Replaying the same key within team-b returns team-b's document only.
        await using var dbBReplay = fixture.CreateContext();
        var serviceBReplay = new DocumentUploadRegistrationService(dbBReplay, lockPool);
        var resBReplay = await serviceBReplay.RegisterAsync(new DocumentUploadRegistrationRequest(
            FileName: "team-b-retry.pdf",
            ContentType: "application/pdf",
            FileSizeBytes: pdfB.Length,
            Sha256Hash: "2222222222222222222222222222222222222222222222222222222222222222",
            ExtractedText: "Team B document",
            PageCount: 1,
            OcrPages: 0,
            UnreadPages: 0,
            PdfBytes: pdfB,
            IdempotencyKey: opKey,
            TeamId: "team-b",
            UploadedBy: "bob"));

        Assert.True(resBReplay.IsIdempotentReplay);
        Assert.Equal(resB.Document.Id, resBReplay.Document.Id);
        Assert.Equal("team-b", resBReplay.Document.TeamId);
    }

    [Fact]
    public async Task IdenticalSha256AcrossDifferentTeams_DoesNotLeakDuplicateLineageAcrossTeams()
    {
        using var fixture = new TestDatabase();
        var lockPool = new UploadLockPool();
        const string sha = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        byte[] pdfBytes = [0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x37];

        await using var dbA = fixture.CreateContext();
        var serviceA = new DocumentUploadRegistrationService(dbA, lockPool);
        var resA = await serviceA.RegisterAsync(new DocumentUploadRegistrationRequest(
            FileName: "team-a-secret-policy.pdf",
            ContentType: "application/pdf",
            FileSizeBytes: pdfBytes.Length,
            Sha256Hash: sha,
            ExtractedText: "Standard Policy Text",
            PageCount: 1,
            OcrPages: 0,
            UnreadPages: 0,
            PdfBytes: pdfBytes,
            IdempotencyKey: null,
            TeamId: "team-a",
            UploadedBy: "alice"));

        await using var dbB1 = fixture.CreateContext();
        var serviceB1 = new DocumentUploadRegistrationService(dbB1, lockPool);
        var resB1 = await serviceB1.RegisterAsync(new DocumentUploadRegistrationRequest(
            FileName: "team-b-policy.pdf",
            ContentType: "application/pdf",
            FileSizeBytes: pdfBytes.Length,
            Sha256Hash: sha,
            ExtractedText: "Standard Policy Text",
            PageCount: 1,
            OcrPages: 0,
            UnreadPages: 0,
            PdfBytes: pdfBytes,
            IdempotencyKey: null,
            TeamId: "team-b",
            UploadedBy: "bob"));

        Assert.Null(resA.Document.DuplicateOfId);
        Assert.Null(resB1.Document.DuplicateOfId);
        Assert.Null(resB1.Document.DuplicateOfFileName);
        Assert.Null(resB1.Document.DuplicateOfUploadedAtUtc);

        // A second upload of the same PDF within team-b links only to team-b's original.
        await using var dbB2 = fixture.CreateContext();
        var serviceB2 = new DocumentUploadRegistrationService(dbB2, lockPool);
        var resB2 = await serviceB2.RegisterAsync(new DocumentUploadRegistrationRequest(
            FileName: "team-b-policy-copy.pdf",
            ContentType: "application/pdf",
            FileSizeBytes: pdfBytes.Length,
            Sha256Hash: sha,
            ExtractedText: "Standard Policy Text",
            PageCount: 1,
            OcrPages: 0,
            UnreadPages: 0,
            PdfBytes: pdfBytes,
            IdempotencyKey: null,
            TeamId: "team-b",
            UploadedBy: "bob"));

        Assert.Equal(resB1.Document.Id, resB2.Document.DuplicateOfId);
        Assert.Equal("team-b-policy.pdf", resB2.Document.DuplicateOfFileName);
        Assert.Equal(resB1.Document.UploadedAtUtc, resB2.Document.DuplicateOfUploadedAtUtc);
    }

    [Fact]
    public async Task ParallelUploadsOfIdenticalPdfAcrossTwoTeams_ProduceIndependentOriginalsPerTeam()
    {
        using var fixture = new TestDatabase();
        var lockPool = new UploadLockPool();
        var sameTimestamp = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
        const string sha = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";
        byte[] pdfBytes = [0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x35];

        var teamATask = Task.Run(async () =>
        {
            await using var db = fixture.CreateContext();
            var service = new DocumentUploadRegistrationService(db, lockPool);
            return await service.RegisterAsync(new DocumentUploadRegistrationRequest(
                FileName: "team-a-original.pdf",
                ContentType: "application/pdf",
                FileSizeBytes: pdfBytes.Length,
                Sha256Hash: sha,
                ExtractedText: "Shared policy template",
                PageCount: 1,
                OcrPages: 0,
                UnreadPages: 0,
                PdfBytes: pdfBytes,
                IdempotencyKey: "shared-batch-key",
                TeamId: "team-a",
                UploadedBy: "alice",
                UploadedAtUtc: sameTimestamp));
        });

        var teamBTask = Task.Run(async () =>
        {
            await using var db = fixture.CreateContext();
            var service = new DocumentUploadRegistrationService(db, lockPool);
            return await service.RegisterAsync(new DocumentUploadRegistrationRequest(
                FileName: "team-b-original.pdf",
                ContentType: "application/pdf",
                FileSizeBytes: pdfBytes.Length,
                Sha256Hash: sha,
                ExtractedText: "Shared policy template",
                PageCount: 1,
                OcrPages: 0,
                UnreadPages: 0,
                PdfBytes: pdfBytes,
                IdempotencyKey: "shared-batch-key",
                TeamId: "team-b",
                UploadedBy: "bob",
                UploadedAtUtc: sameTimestamp));
        });

        var results = await Task.WhenAll(teamATask, teamBTask);

        Assert.All(results, r =>
        {
            Assert.False(r.IsIdempotentReplay);
            Assert.Null(r.Document.DuplicateOfId);
            Assert.Null(r.Document.DuplicateOfFileName);
            Assert.Null(r.Document.DuplicateOfUploadedAtUtc);
        });
        Assert.NotEqual(results[0].Document.Id, results[1].Document.Id);
    }
}
