using System.Collections.Concurrent;
using System.Data.Common;
using System.Text.Json;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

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

    [Fact]
    public async Task RetentionDryRun_ExecutesSqlCountQueriesWithoutLoadingTableRows()
    {
        using var fixture = new TestDatabase();
        var now = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
        await SeedRetentionFixturesAsync(fixture, now);

        // Ensure default policy row exists before capturing preview SQL.
        await using (var initDb = fixture.CreateContext())
        {
            await new RetentionService(initDb).GetPolicyAsync();
        }

        var interceptor = new SqlCaptureInterceptor();
        await using var db = fixture.CreateContext(interceptor);
        var service = new RetentionService(db);

        var preview = await service.RunAsync("auditor", dryRun: true, asOfUtc: now);

        Assert.Equal(1, preview.ExpiredPdfsCount);
        Assert.Equal(1, preview.ExpiredExtractedTextsCount);
        Assert.Equal(1, preview.ExpiredAgentStepsCount);
        Assert.Equal(0, preview.ExpiredAuditLogsCount);
        Assert.Equal(1, preview.SkippedLegalHoldCount);

        var tableQueries = interceptor.Commands
            .Where(c =>
                c.CommandText.Contains("insurance_documents", StringComparison.OrdinalIgnoreCase) ||
                c.CommandText.Contains("document_files", StringComparison.OrdinalIgnoreCase) ||
                c.CommandText.Contains("agent_step_logs", StringComparison.OrdinalIgnoreCase) ||
                c.CommandText.Contains("audit_logs", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.Equal(5, tableQueries.Count);
        Assert.All(tableQueries, cmd =>
        {
            Assert.Contains("COUNT(", cmd.CommandText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("WHERE", cmd.CommandText, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public async Task RetentionExecute_PurgesMultipleBatches_WithBoundedParametersAndExactCounts()
    {
        using var fixture = new TestDatabase();
        var now = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
        var oldDate = now.AddDays(-400);
        var oldAuditDate = now.AddDays(-3000);
        var freshDate = now.AddDays(-10);

        const int expiredCount = RetentionService.PurgeBatchSize * 2 + 125; // 1,125 (> 2 batches)
        const int heldCount = 15;
        const int freshCount = 20;
        const int freshAuditCount = 10;

        await using (var seedDb = fixture.CreateContext())
        {
            var docs = new List<InsuranceDocument>(expiredCount + heldCount + freshCount);
            var files = new List<DocumentFile>(expiredCount + heldCount + freshCount);

            for (var i = 0; i < expiredCount; i++)
            {
                var doc = new InsuranceDocument
                {
                    FileName = $"expired_{i}.pdf",
                    Sha256Hash = $"exp-hash-{i:D5}",
                    ExtractedText = $"Expired text {i}",
                    Status = ProcessingStatus.Completed,
                    UploadedAtUtc = oldDate.AddMinutes(-i),
                    LegalHold = false,
                    AgentSteps =
                    [
                        new AgentStepLog
                        {
                            StepOrder = 1,
                            AgentName = "LocalClassifierAgent",
                            ModelName = "local",
                            ExecutedAtUtc = oldDate.AddMinutes(-i)
                        }
                    ]
                };
                docs.Add(doc);
                files.Add(new DocumentFile { DocumentId = doc.Id, Content = [0x25, 0x50] });
            }

            for (var i = 0; i < heldCount; i++)
            {
                var doc = new InsuranceDocument
                {
                    FileName = $"held_{i}.pdf",
                    Sha256Hash = $"held-hash-{i:D5}",
                    ExtractedText = $"Held text {i}",
                    Status = ProcessingStatus.Completed,
                    UploadedAtUtc = oldDate.AddMinutes(-i),
                    LegalHold = true,
                    LegalHoldReason = "Active litigation",
                    AgentSteps =
                    [
                        new AgentStepLog
                        {
                            StepOrder = 1,
                            AgentName = "LocalClassifierAgent",
                            ModelName = "local",
                            ExecutedAtUtc = oldDate.AddMinutes(-i)
                        }
                    ]
                };
                docs.Add(doc);
                files.Add(new DocumentFile { DocumentId = doc.Id, Content = [0x25, 0x50] });
            }

            for (var i = 0; i < freshCount; i++)
            {
                var doc = new InsuranceDocument
                {
                    FileName = $"fresh_{i}.pdf",
                    Sha256Hash = $"fresh-hash-{i:D5}",
                    ExtractedText = $"Fresh text {i}",
                    Status = ProcessingStatus.Completed,
                    UploadedAtUtc = freshDate,
                    LegalHold = false,
                    AgentSteps =
                    [
                        new AgentStepLog
                        {
                            StepOrder = 1,
                            AgentName = "LocalClassifierAgent",
                            ModelName = "local",
                            ExecutedAtUtc = freshDate
                        }
                    ]
                };
                docs.Add(doc);
                files.Add(new DocumentFile { DocumentId = doc.Id, Content = [0x25, 0x50] });
            }

            seedDb.Documents.AddRange(docs);
            seedDb.DocumentFiles.AddRange(files);

            var audits = new List<AuditLog>(expiredCount + freshAuditCount);
            for (var i = 0; i < expiredCount; i++)
            {
                audits.Add(new AuditLog
                {
                    EventType = "HistoricalEvent",
                    Severity = "Info",
                    Actor = "system",
                    Message = $"Historical log {i}",
                    CreatedAtUtc = oldAuditDate.AddMinutes(-i)
                });
            }

            for (var i = 0; i < freshAuditCount; i++)
            {
                audits.Add(new AuditLog
                {
                    EventType = "RecentEvent",
                    Severity = "Info",
                    Actor = "system",
                    Message = $"Recent log {i}",
                    CreatedAtUtc = freshDate
                });
            }

            seedDb.AuditLogs.AddRange(audits);
            await seedDb.SaveChangesAsync();
        }

        // Dry-run preview matches exact counts before purge.
        await using (var previewDb = fixture.CreateContext())
        {
            var preview = await new RetentionService(previewDb).RunAsync("admin", dryRun: true, asOfUtc: now);
            Assert.Equal(expiredCount, preview.ExpiredPdfsCount);
            Assert.Equal(expiredCount, preview.ExpiredExtractedTextsCount);
            Assert.Equal(expiredCount, preview.ExpiredAgentStepsCount);
            Assert.Equal(expiredCount, preview.ExpiredAuditLogsCount);
            Assert.Equal(heldCount, preview.SkippedLegalHoldCount);
        }

        // Execute purge with SQL command interception to verify batching & parameter bounds.
        var interceptor = new SqlCaptureInterceptor();
        RetentionRunReport report;
        await using (var purgeDb = fixture.CreateContext(interceptor))
        {
            report = await new RetentionService(purgeDb).RunAsync("admin", dryRun: false, asOfUtc: now);
        }

        Assert.False(report.DryRun);
        Assert.Equal(expiredCount, report.ExpiredPdfsCount);
        Assert.Equal(expiredCount, report.ExpiredExtractedTextsCount);
        Assert.Equal(expiredCount, report.ExpiredAgentStepsCount);
        Assert.Equal(expiredCount, report.ExpiredAuditLogsCount);
        Assert.Equal(heldCount, report.SkippedLegalHoldCount);

        var expectedBatches = (int)Math.Ceiling((double)expiredCount / RetentionService.PurgeBatchSize);
        Assert.True(expectedBatches >= 3);

        // Verify every executed SQL command stays within bounded parameter/collection limits.
        var deleteFileCommands = interceptor.Commands
            .Where(c => c.CommandText.StartsWith("DELETE FROM \"document_files\"", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var updateTextCommands = interceptor.Commands
            .Where(c => c.CommandText.StartsWith("UPDATE \"insurance_documents\"", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var deleteStepCommands = interceptor.Commands
            .Where(c => c.CommandText.StartsWith("DELETE FROM \"agent_step_logs\"", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var deleteAuditCommands = interceptor.Commands
            .Where(c => c.CommandText.StartsWith("DELETE FROM \"audit_logs\"", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.Equal(expectedBatches, deleteFileCommands.Count);
        Assert.Equal(expectedBatches, updateTextCommands.Count);
        Assert.Equal(expectedBatches, deleteStepCommands.Count);
        Assert.Equal(expectedBatches, deleteAuditCommands.Count);

        foreach (var cmd in deleteFileCommands.Concat(deleteStepCommands).Concat(deleteAuditCommands))
        {
            Assert.InRange(cmd.ParameterCount, 1, RetentionService.PurgeBatchSize);
            Assert.True(cmd.MaxCollectionParameterLength <= RetentionService.PurgeBatchSize,
                $"Expected collection parameter length <= {RetentionService.PurgeBatchSize}, got {cmd.MaxCollectionParameterLength}.");
        }

        foreach (var cmd in updateTextCommands)
        {
            // 1 parameter for the new ExtractedText value + up to PurgeBatchSize ID parameters.
            Assert.InRange(cmd.ParameterCount, 2, RetentionService.PurgeBatchSize + 1);
            Assert.True(cmd.MaxCollectionParameterLength <= RetentionService.PurgeBatchSize,
                $"Expected collection parameter length <= {RetentionService.PurgeBatchSize}, got {cmd.MaxCollectionParameterLength}.");
        }

        Assert.All(interceptor.Commands, cmd => Assert.True(cmd.ParameterCount <= 1000,
            $"SQL command exceeded 1,000 parameters ({cmd.ParameterCount}): {cmd.CommandText[..Math.Min(120, cmd.CommandText.Length)]}"));

        // Verify post-purge database state.
        await using var verifyDb = fixture.CreateContext();
        Assert.Equal(heldCount + freshCount, await verifyDb.DocumentFiles.CountAsync());
        Assert.Equal(heldCount + freshCount, await verifyDb.Documents.CountAsync(d => d.ExtractedText != string.Empty));
        Assert.Equal(heldCount + freshCount, await verifyDb.AgentSteps.CountAsync());
        Assert.Equal(expiredCount, await verifyDb.DeletionTombstones.CountAsync(t => t.Scope == "PdfOnly"));

        // All legal-hold documents and their artifacts are untouched.
        Assert.Equal(heldCount, await verifyDb.Documents.CountAsync(d => d.LegalHold && d.ExtractedText != string.Empty));
        Assert.Equal(heldCount, await verifyDb.AgentSteps.CountAsync(s => s.InsuranceDocument!.LegalHold));

        // Exactly freshAuditCount + 1 RetentionExecuted audit log remain.
        Assert.Equal(freshAuditCount + 1, await verifyDb.AuditLogs.CountAsync());
        var retentionAudit = await verifyDb.AuditLogs.SingleAsync(a => a.EventType == "RetentionExecuted");
        var serializedReport = JsonSerializer.Deserialize<RetentionRunReport>(retentionAudit.MetadataJson);
        Assert.Equal(report, serializedReport);
    }

    [Fact]
    public async Task RetentionRun_HandlesNonUtcOffsetsAndStrictCutoffBoundary()
    {
        using var fixture = new TestDatabase();
        // 2026-12-17T15:00:00+03:00 == 2026-12-17T12:00:00Z
        var asOfPlusThree = new DateTimeOffset(2026, 12, 17, 15, 0, 0, TimeSpan.FromHours(3));
        var pdfCutoffUtc = asOfPlusThree.ToUniversalTime().AddDays(-365);

        Guid justExpiredId;
        Guid exactBoundaryId;
        Guid offsetExpiredId;

        await using (var seedDb = fixture.CreateContext())
        {
            var justExpired = new InsuranceDocument
            {
                FileName = "just_expired.pdf",
                Sha256Hash = "h-just-exp",
                ExtractedText = "Expired by 1 second",
                Status = ProcessingStatus.Completed,
                UploadedAtUtc = pdfCutoffUtc.AddSeconds(-1)
            };
            var exactBoundary = new InsuranceDocument
            {
                FileName = "exact_boundary.pdf",
                Sha256Hash = "h-boundary",
                ExtractedText = "Exactly at cutoff - must remain",
                Status = ProcessingStatus.Completed,
                UploadedAtUtc = pdfCutoffUtc
            };
            var offsetExpired = new InsuranceDocument
            {
                FileName = "offset_expired.pdf",
                Sha256Hash = "h-offset-exp",
                ExtractedText = "Non-UTC offset before cutoff",
                Status = ProcessingStatus.Completed,
                UploadedAtUtc = pdfCutoffUtc.AddMinutes(-5).ToOffset(TimeSpan.FromHours(5))
            };

            seedDb.Documents.AddRange(justExpired, exactBoundary, offsetExpired);
            seedDb.DocumentFiles.AddRange(
                new DocumentFile { DocumentId = justExpired.Id, Content = [0x25, 0x50] },
                new DocumentFile { DocumentId = exactBoundary.Id, Content = [0x25, 0x50] },
                new DocumentFile { DocumentId = offsetExpired.Id, Content = [0x25, 0x50] });
            await seedDb.SaveChangesAsync();

            justExpiredId = justExpired.Id;
            exactBoundaryId = exactBoundary.Id;
            offsetExpiredId = offsetExpired.Id;
        }

        await using (var db = fixture.CreateContext())
        {
            var service = new RetentionService(db);
            var preview = await service.RunAsync("admin", dryRun: true, asOfUtc: asOfPlusThree);
            Assert.Equal(2, preview.ExpiredPdfsCount);
            Assert.Equal(2, preview.ExpiredExtractedTextsCount);

            var purge = await service.RunAsync("admin", dryRun: false, asOfUtc: asOfPlusThree);
            Assert.Equal(2, purge.ExpiredPdfsCount);
            Assert.Equal(2, purge.ExpiredExtractedTextsCount);
        }

        await using var verifyDb = fixture.CreateContext();
        Assert.Null(await verifyDb.DocumentFiles.FindAsync(justExpiredId));
        Assert.Null(await verifyDb.DocumentFiles.FindAsync(offsetExpiredId));
        Assert.NotNull(await verifyDb.DocumentFiles.FindAsync(exactBoundaryId));
        Assert.NotEmpty((await verifyDb.Documents.FindAsync(exactBoundaryId))!.ExtractedText);
    }

    private sealed record CapturedSqlCommand(string CommandText, int ParameterCount, int MaxCollectionParameterLength);

    private sealed class SqlCaptureInterceptor : DbCommandInterceptor
    {
        public ConcurrentQueue<CapturedSqlCommand> Commands { get; } = new();

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Capture(command);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Capture(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Capture(command);
            return base.NonQueryExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Capture(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<object> ScalarExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            Capture(command);
            return base.ScalarExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            Capture(command);
            return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void Capture(DbCommand command)
        {
            var maxCollectionLength = 0;
            foreach (DbParameter parameter in command.Parameters)
            {
                if (parameter.Value is string s && s.Length >= 2 && s[0] == '[' && s[^1] == ']')
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(s);
                        if (doc.RootElement.ValueKind == JsonValueKind.Array)
                        {
                            maxCollectionLength = Math.Max(maxCollectionLength, doc.RootElement.GetArrayLength());
                        }
                    }
                    catch (JsonException)
                    {
                    }
                }
            }

            Commands.Enqueue(new CapturedSqlCommand(command.CommandText, command.Parameters.Count, maxCollectionLength));
        }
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
