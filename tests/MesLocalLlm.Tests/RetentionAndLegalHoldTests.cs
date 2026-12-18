using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace MesLocalLlm.Tests;

/// <summary>
/// G3 acceptance tests: dry-run counts only, expired data purged while LegalHold stays intact,
/// and tombstone replay re-deletes resurrected records during a backup restore drill.
/// </summary>
public sealed class RetentionAndLegalHoldTests
{
    [Fact]
    public async Task RetentionDryRun_CountsCandidatesWithoutDeletingAnything()
    {
        using var fixture = new TestDatabase();
        var now = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
        var (expiredId, heldId, freshId) = await SeedRetentionFixturesAsync(fixture, now);

        await using var db = fixture.CreateContext();
        var service = new RetentionService(db);

        var preview = await service.RunAsync("admin", dryRun: true, asOfUtc: now);

        Assert.True(preview.DryRun);
        Assert.Equal(1, preview.ExpiredPdfsCount);
        Assert.Equal(1, preview.ExpiredExtractedTextsCount);
        Assert.Equal(1, preview.ExpiredAgentStepsCount);
        Assert.Equal(1, preview.SkippedLegalHoldCount);

        // Dry run must leave all data untouched.
        Assert.Equal(3, await db.DocumentFiles.CountAsync());
        Assert.NotEmpty((await db.Documents.FindAsync(expiredId))!.ExtractedText);
        Assert.NotNull(await db.DocumentFiles.FindAsync(heldId));
        Assert.NotNull(await db.DocumentFiles.FindAsync(freshId));
    }

    [Fact]
    public async Task RetentionExecute_PurgesExpired_PreservesLegalHold_AndTombstoneReplayPreventsResurrection()
    {
        using var fixture = new TestDatabase();
        var now = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
        var (expiredId, heldId, freshId) = await SeedRetentionFixturesAsync(fixture, now);

        await using (var db = fixture.CreateContext())
        {
            var service = new RetentionService(db);
            var report = await service.RunAsync("admin", dryRun: false, asOfUtc: now);

            Assert.False(report.DryRun);
            Assert.Equal(1, report.ExpiredPdfsCount);
            Assert.Equal(1, report.ExpiredExtractedTextsCount);
            Assert.Equal(1, report.ExpiredAgentStepsCount);
            Assert.Equal(1, report.SkippedLegalHoldCount);
        }

        await using (var verifyDb = fixture.CreateContext())
        {
            // Expired non-held document lost its PDF, extracted text, and agent step.
            Assert.Null(await verifyDb.DocumentFiles.FindAsync(expiredId));
            Assert.Equal(string.Empty, (await verifyDb.Documents.FindAsync(expiredId))!.ExtractedText);
            Assert.Equal(0, await verifyDb.AgentSteps.CountAsync(s => s.InsuranceDocumentId == expiredId));

            // Legal hold document & fresh document remain 100% intact.
            Assert.NotNull(await verifyDb.DocumentFiles.FindAsync(heldId));
            Assert.NotEmpty((await verifyDb.Documents.FindAsync(heldId))!.ExtractedText);
            Assert.NotNull(await verifyDb.DocumentFiles.FindAsync(freshId));

            // Simulate backup restore drill: old expired PDF resurrects from a restored snapshot.
            verifyDb.DocumentFiles.Add(new DocumentFile { DocumentId = expiredId, Content = [1, 2, 3, 4] });
            await verifyDb.SaveChangesAsync();
            Assert.NotNull(await verifyDb.DocumentFiles.FindAsync(expiredId));

            // Replay deletion tombstones -> resurrected PDF is immediately deleted again!
            var service = new RetentionService(verifyDb);
            var replay = await service.ReplayTombstonesAsync("admin");
            Assert.Equal(1, replay.PdfsReDeleted);
            Assert.Null(await verifyDb.DocumentFiles.AsNoTracking().FirstOrDefaultAsync(f => f.DocumentId == expiredId));
        }
    }

    [Fact]
    public async Task ReplayTombstonesAsync_WhenPdfOnlyTombstoneTargetsLegalHoldDocument_PreservesDocumentFileUntilHoldReleased()
    {
        using var fixture = new TestDatabase();
        var heldDoc = new InsuranceDocument
        {
            FileName = "held_litigation.pdf",
            Sha256Hash = "h-held-replay",
            ExtractedText = "Litigation text",
            Status = ProcessingStatus.Completed,
            LegalHold = true,
            LegalHoldReason = "Active dispute"
        };

        await using (var seedDb = fixture.CreateContext())
        {
            seedDb.Documents.Add(heldDoc);
            seedDb.DocumentFiles.Add(new DocumentFile { DocumentId = heldDoc.Id, Content = [0x25, 0x50, 0x44, 0x46] });
            seedDb.DeletionTombstones.Add(new DeletionTombstone
            {
                DocumentId = heldDoc.Id,
                Sha256Hash = heldDoc.Sha256Hash,
                Scope = "PdfOnly",
                Actor = "admin",
                Reason = "Prior retention purge",
                DeletedAtUtc = DateTimeOffset.UtcNow.AddDays(-1)
            });
            await seedDb.SaveChangesAsync();
        }

        await using (var replayDb = fixture.CreateContext())
        {
            var service = new RetentionService(replayDb);
            var report = await service.ReplayTombstonesAsync("admin");
            var remainingFile = await replayDb.DocumentFiles.AsNoTracking().FirstOrDefaultAsync(f => f.DocumentId == heldDoc.Id);

            Assert.Equal(1, report.TombstonesChecked);
            Assert.Equal(0, report.PdfsReDeleted);
            Assert.NotNull(remainingFile);

            // Once legal hold is released, replaying tombstones removes the PDF as expected.
            Assert.True(await service.SetLegalHoldAsync(heldDoc.Id, hold: false, reason: null, actor: "admin"));
            var replayAfterRelease = await service.ReplayTombstonesAsync("admin");
            Assert.Equal(1, replayAfterRelease.PdfsReDeleted);
            Assert.Null(await replayDb.DocumentFiles.AsNoTracking().FirstOrDefaultAsync(f => f.DocumentId == heldDoc.Id));
        }
    }

    [Fact]
    public async Task ReplayTombstonesAsync_WithMixedHeldAndUnheldPdfOnlyTombstones_OnlyDeletesUnheldPdf()
    {
        using var fixture = new TestDatabase();
        var heldDoc = new InsuranceDocument
        {
            FileName = "held_mixed.pdf",
            Sha256Hash = "h-held-mixed",
            ExtractedText = "Held text",
            Status = ProcessingStatus.Completed,
            LegalHold = true
        };
        var unheldDoc = new InsuranceDocument
        {
            FileName = "unheld_mixed.pdf",
            Sha256Hash = "h-unheld-mixed",
            ExtractedText = "Unheld text",
            Status = ProcessingStatus.Completed,
            LegalHold = false
        };

        await using (var seedDb = fixture.CreateContext())
        {
            seedDb.Documents.AddRange(heldDoc, unheldDoc);
            seedDb.DocumentFiles.AddRange(
                new DocumentFile { DocumentId = heldDoc.Id, Content = [1, 2, 3] },
                new DocumentFile { DocumentId = unheldDoc.Id, Content = [4, 5, 6] });
            seedDb.DeletionTombstones.AddRange(
                new DeletionTombstone { DocumentId = heldDoc.Id, Sha256Hash = heldDoc.Sha256Hash, Scope = "PdfOnly", Actor = "admin" },
                new DeletionTombstone { DocumentId = unheldDoc.Id, Sha256Hash = unheldDoc.Sha256Hash, Scope = "PdfOnly", Actor = "admin" });
            await seedDb.SaveChangesAsync();
        }

        await using var replayDb = fixture.CreateContext();
        var report = await new RetentionService(replayDb).ReplayTombstonesAsync("admin");

        Assert.Equal(2, report.TombstonesChecked);
        Assert.Equal(1, report.PdfsReDeleted);
        Assert.NotNull(await replayDb.DocumentFiles.AsNoTracking().FirstOrDefaultAsync(f => f.DocumentId == heldDoc.Id));
        Assert.Null(await replayDb.DocumentFiles.AsNoTracking().FirstOrDefaultAsync(f => f.DocumentId == unheldDoc.Id));
    }

    private static async Task<(Guid ExpiredId, Guid HeldId, Guid FreshId)> SeedRetentionFixturesAsync(
        TestDatabase fixture,
        DateTimeOffset now)
    {
        await using var db = fixture.CreateContext();
        var oldDate = now.AddDays(-400);
        var freshDate = now.AddDays(-10);

        var expired = new InsuranceDocument
        {
            FileName = "old_expired.pdf",
            Sha256Hash = "h-exp",
            ExtractedText = "Old expired text",
            Status = ProcessingStatus.Completed,
            UploadedAtUtc = oldDate,
            LegalHold = false,
            AgentSteps = [new AgentStepLog { StepOrder = 1, AgentName = "LocalClassifierAgent", ModelName = "local", ExecutedAtUtc = oldDate }]
        };
        var held = new InsuranceDocument
        {
            FileName = "old_legal_hold.pdf",
            Sha256Hash = "h-hold",
            ExtractedText = "Litigation hold text",
            Status = ProcessingStatus.Completed,
            UploadedAtUtc = oldDate,
            LegalHold = true,
            LegalHoldReason = "Active litigation #2026-44",
            AgentSteps = [new AgentStepLog { StepOrder = 1, AgentName = "LocalClassifierAgent", ModelName = "local", ExecutedAtUtc = oldDate }]
        };
        var fresh = new InsuranceDocument
        {
            FileName = "recent.pdf",
            Sha256Hash = "h-fresh",
            ExtractedText = "Recent text",
            Status = ProcessingStatus.Completed,
            UploadedAtUtc = freshDate,
            LegalHold = false,
            AgentSteps = [new AgentStepLog { StepOrder = 1, AgentName = "LocalClassifierAgent", ModelName = "local", ExecutedAtUtc = freshDate }]
        };

        db.Documents.AddRange(expired, held, fresh);
        db.DocumentFiles.AddRange(
            new DocumentFile { DocumentId = expired.Id, Content = [0x25, 0x50] },
            new DocumentFile { DocumentId = held.Id, Content = [0x25, 0x50] },
            new DocumentFile { DocumentId = fresh.Id, Content = [0x25, 0x50] });
        await db.SaveChangesAsync();

        return (expired.Id, held.Id, fresh.Id);
    }
}
