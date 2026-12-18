using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Infrastructure.Data;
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
}
