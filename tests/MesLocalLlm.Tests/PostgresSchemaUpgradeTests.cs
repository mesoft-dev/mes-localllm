using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Infrastructure.Data;
using MesLocalLlm.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace MesLocalLlm.Tests;

/// <summary>
/// T5 PostgreSQL integration test: verifies EnsureCreatedAsync + idempotent SchemaUpgrade.ApplyAsync
/// against a real PostgreSQL instance when TEST_POSTGRES_CONNECTION is provided (e.g. in CI).
/// </summary>
public sealed class PostgresSchemaUpgradeTests
{
    [Fact]
    [Trait("Category", "PostgresIntegration")]
    public async Task SchemaUpgrade_IsIdempotentOnRealPostgres_EmptyAndPopulated()
    {
        var connStr = Environment.GetEnvironmentVariable("TEST_POSTGRES_CONNECTION");
        if (string.IsNullOrWhiteSpace(connStr))
        {
            // Skipped gracefully in local offline test runs without PostgreSQL.
            return;
        }

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connStr)
            .Options;

        await using var db = new AppDbContext(options);
        await db.Database.EnsureCreatedAsync();

        // First upgrade pass on empty database.
        await SchemaUpgrade.ApplyAsync(db);

        // Insert a document + case and re-run SchemaUpgrade to prove populated upgrade safety.
        var doc = new InsuranceDocument
        {
            FileName = "pg_ci_smoke.pdf",
            Sha256Hash = Guid.NewGuid().ToString("N"),
            Status = ProcessingStatus.Completed,
            ReviewDecision = ReviewDecision.Pending
        };
        db.Documents.Add(doc);
        await db.SaveChangesAsync();

        // Simulate legacy global idempotency index and verify SchemaUpgrade drops it cleanly.
        await db.Database.ExecuteSqlRawAsync(
            """CREATE UNIQUE INDEX IF NOT EXISTS ux_insurance_documents_idempotency_key ON insurance_documents ("IdempotencyKey") WHERE "IdempotencyKey" IS NOT NULL""");

        await SchemaUpgrade.ApplyAsync(db);

        var sharedKey = $"pg-upgrade-key-{Guid.NewGuid():N}";
        db.Documents.AddRange(
            new InsuranceDocument
            {
                FileName = "team_a.pdf",
                Sha256Hash = Guid.NewGuid().ToString("N"),
                TeamId = "team-a",
                IdempotencyKey = sharedKey,
                Status = ProcessingStatus.Completed
            },
            new InsuranceDocument
            {
                FileName = "team_b.pdf",
                Sha256Hash = Guid.NewGuid().ToString("N"),
                TeamId = "team-b",
                IdempotencyKey = sharedKey,
                Status = ProcessingStatus.Completed
            });
        await db.SaveChangesAsync();

        Assert.Equal(1, await db.Documents.AsNoTracking().WhereAwaitingReview().CountAsync(d => d.Id == doc.Id));
        Assert.Equal(2, await db.Documents.AsNoTracking().CountAsync(d => d.IdempotencyKey == sharedKey));
    }

    [Fact]
    [Trait("Category", "PostgresIntegration")]
    public async Task RetentionService_DryRunAndPurge_FilterCutoffsInSqlOnRealPostgres()
    {
        var connStr = Environment.GetEnvironmentVariable("TEST_POSTGRES_CONNECTION");
        if (string.IsNullOrWhiteSpace(connStr))
        {
            return;
        }

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connStr)
            .Options;

        await using var db = new AppDbContext(options);
        await db.Database.EnsureCreatedAsync();
        await SchemaUpgrade.ApplyAsync(db);

        var now = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
        var oldDate = now.AddDays(-400);

        var expired = new InsuranceDocument
        {
            FileName = $"pg_expired_{Guid.NewGuid():N}.pdf",
            Sha256Hash = Guid.NewGuid().ToString("N"),
            ExtractedText = "PG expired text",
            Status = ProcessingStatus.Completed,
            UploadedAtUtc = oldDate,
            LegalHold = false,
            AgentSteps = [new AgentStepLog { StepOrder = 1, AgentName = "Classifier", ModelName = "local", ExecutedAtUtc = oldDate }]
        };
        var held = new InsuranceDocument
        {
            FileName = $"pg_held_{Guid.NewGuid():N}.pdf",
            Sha256Hash = Guid.NewGuid().ToString("N"),
            ExtractedText = "PG held text",
            Status = ProcessingStatus.Completed,
            UploadedAtUtc = oldDate,
            LegalHold = true,
            LegalHoldReason = "PG integration hold",
            AgentSteps = [new AgentStepLog { StepOrder = 1, AgentName = "Classifier", ModelName = "local", ExecutedAtUtc = oldDate }]
        };

        db.Documents.AddRange(expired, held);
        db.DocumentFiles.AddRange(
            new DocumentFile { DocumentId = expired.Id, Content = [0x25, 0x50] },
            new DocumentFile { DocumentId = held.Id, Content = [0x25, 0x50] });
        await db.SaveChangesAsync();

        var service = new RetentionService(db);
        var preview = await service.RunAsync("pg-ci", dryRun: true, asOfUtc: now);
        Assert.True(preview.ExpiredPdfsCount >= 1);
        Assert.True(preview.ExpiredExtractedTextsCount >= 1);
        Assert.True(preview.ExpiredAgentStepsCount >= 1);
        Assert.True(preview.SkippedLegalHoldCount >= 1);

        var purge = await service.RunAsync("pg-ci", dryRun: false, asOfUtc: now);
        Assert.True(purge.ExpiredPdfsCount >= 1);
        Assert.Null(await db.DocumentFiles.AsNoTracking().FirstOrDefaultAsync(f => f.DocumentId == expired.Id));
        Assert.Equal(string.Empty, (await db.Documents.AsNoTracking().FirstAsync(d => d.Id == expired.Id)).ExtractedText);
        Assert.Equal(0, await db.AgentSteps.AsNoTracking().CountAsync(s => s.InsuranceDocumentId == expired.Id));
        Assert.Equal(1, await db.DeletionTombstones.AsNoTracking().CountAsync(t => t.DocumentId == expired.Id && t.Scope == "PdfOnly"));

        Assert.NotNull(await db.DocumentFiles.AsNoTracking().FirstOrDefaultAsync(f => f.DocumentId == held.Id));
        Assert.NotEmpty((await db.Documents.AsNoTracking().FirstAsync(d => d.Id == held.Id)).ExtractedText);
        Assert.Equal(1, await db.AgentSteps.AsNoTracking().CountAsync(s => s.InsuranceDocumentId == held.Id));
    }
}
