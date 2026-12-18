using System.Data.Common;
using MesLocalLlm.Core.DTOs;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace MesLocalLlm.Tests;

/// <summary>
/// T4 acceptance tests: SQL-side dashboard aggregations produce exact parity with the
/// legacy in-memory calculation across 1,000 synthetic rows without materializing row data.
/// </summary>
public sealed class DashboardSqlAggregationTests
{
    private sealed class CountingCommandInterceptor : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Commands.Add(command.CommandText);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<object> ScalarExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            Commands.Add(command.CommandText);
            return base.ScalarExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Commands.Add(command.CommandText);
            return base.NonQueryExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private static DashboardSummaryDto ComputeLegacySummary(IReadOnlyCollection<InsuranceDocument> docs)
    {
        var total = docs.Count;
        var localOnly = docs.Count(d => !d.DataLeftNetwork);
        var frontierEscalated = docs.Count(d => d.DataLeftNetwork);
        var compliant = docs.Count(d => d.ComplianceStatus == ComplianceStatus.Compliant);
        var flagged = docs.Count(d => d.ComplianceStatus is ComplianceStatus.NeedsReview or ComplianceStatus.NonCompliant);
        var pendingReview = docs.Count(d => d.Status == ProcessingStatus.Completed && d.ReviewDecision == ReviewDecision.Pending);
        var zeroEgressPct = total == 0 ? 100.0 : Math.Round((double)localOnly / total * 100.0, 1);
        var breakdown = docs.GroupBy(d => d.Category.ToString()).ToDictionary(g => g.Key, g => g.Count());

        return new DashboardSummaryDto(
            total,
            localOnly,
            frontierEscalated,
            compliant,
            flagged,
            pendingReview,
            zeroEgressPct,
            breakdown);
    }

    private static void AssertSummaryEqual(DashboardSummaryDto expected, DashboardSummaryDto actual)
    {
        Assert.Equal(expected.TotalDocuments, actual.TotalDocuments);
        Assert.Equal(expected.LocalOnlyDocuments, actual.LocalOnlyDocuments);
        Assert.Equal(expected.FrontierEscalatedDocuments, actual.FrontierEscalatedDocuments);
        Assert.Equal(expected.CompliantDocuments, actual.CompliantDocuments);
        Assert.Equal(expected.FlaggedDocuments, actual.FlaggedDocuments);
        Assert.Equal(expected.PendingReviewDocuments, actual.PendingReviewDocuments);
        Assert.Equal(expected.ZeroEgressPercentage, actual.ZeroEgressPercentage);
        Assert.Equal(expected.CategoryBreakdown, actual.CategoryBreakdown);
    }

    [Fact]
    public async Task SqlDashboardSummary_MatchesLegacyInMemoryCounts_On1000SyntheticDocuments()
    {
        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();

        var categories = Enum.GetValues<DocumentCategory>();
        var compliances = Enum.GetValues<ComplianceStatus>();
        var statuses = Enum.GetValues<ProcessingStatus>();
        var decisions = Enum.GetValues<ReviewDecision>();

        var seed = new List<InsuranceDocument>(1000);
        for (var i = 0; i < 1000; i++)
        {
            seed.Add(new InsuranceDocument
            {
                FileName = $"doc_{i:0000}.pdf",
                Sha256Hash = $"hash_{i:0000}",
                Category = categories[i % categories.Length],
                ComplianceStatus = compliances[i % compliances.Length],
                Status = statuses[i % statuses.Length],
                ReviewDecision = decisions[i % decisions.Length],
                DataLeftNetwork = i % 10 == 0
            });
        }

        db.Documents.AddRange(seed);
        await db.SaveChangesAsync();

        // Compute via SQL-side T4 query.
        var sqlSummary = await DocumentQueries.GetDashboardSummaryAsync(db.Documents.AsNoTracking());

        // Compare against legacy in-memory reference calculation.
        var all = await db.Documents.AsNoTracking().ToListAsync();
        var expectedTotal = all.Count;
        var expectedLocal = all.Count(d => !d.DataLeftNetwork);
        var expectedFrontier = all.Count(d => d.DataLeftNetwork);
        var expectedCompliant = all.Count(d => d.ComplianceStatus == ComplianceStatus.Compliant);
        var expectedFlagged = all.Count(d => d.ComplianceStatus is ComplianceStatus.NeedsReview or ComplianceStatus.NonCompliant);
        var expectedPendingReview = all.Count(d => d.Status == ProcessingStatus.Completed && d.ReviewDecision == ReviewDecision.Pending);
        var expectedZeroEgress = Math.Round((double)expectedLocal / expectedTotal * 100.0, 1);
        var expectedBreakdown = all.GroupBy(d => d.Category.ToString()).ToDictionary(g => g.Key, g => g.Count());

        Assert.Equal(expectedTotal, sqlSummary.TotalDocuments);
        Assert.Equal(expectedLocal, sqlSummary.LocalOnlyDocuments);
        Assert.Equal(expectedFrontier, sqlSummary.FrontierEscalatedDocuments);
        Assert.Equal(expectedCompliant, sqlSummary.CompliantDocuments);
        Assert.Equal(expectedFlagged, sqlSummary.FlaggedDocuments);
        Assert.Equal(expectedPendingReview, sqlSummary.PendingReviewDocuments);
        Assert.Equal(expectedZeroEgress, sqlSummary.ZeroEgressPercentage);
        Assert.Equal(expectedBreakdown, sqlSummary.CategoryBreakdown);
    }

    [Fact]
    public async Task SqlDashboardSummary_EmptyTable_RunsAtMost2SqlCommands_AndReturnsDefaults()
    {
        using var fixture = new TestDatabase();
        var interceptor = new CountingCommandInterceptor();
        await using var db = fixture.CreateContext(interceptor);

        var summary = await DocumentQueries.GetDashboardSummaryAsync(db.Documents.AsNoTracking());

        Assert.InRange(interceptor.Commands.Count, 1, 2);
        AssertSummaryEqual(ComputeLegacySummary([]), summary);
        Assert.Equal(100.0, summary.ZeroEgressPercentage);
        Assert.Empty(summary.CategoryBreakdown);
    }

    [Fact]
    public async Task SqlDashboardSummary_PopulatedAndTeamFiltered_RunsAtMost2SqlCommands_AndMatchesLegacy()
    {
        using var fixture = new TestDatabase();
        var categories = Enum.GetValues<DocumentCategory>();
        var compliances = Enum.GetValues<ComplianceStatus>();
        var statuses = Enum.GetValues<ProcessingStatus>();
        var decisions = Enum.GetValues<ReviewDecision>();
        var teams = new[] { "team-alpha", "team-beta", "team-gamma" };

        var seed = new List<InsuranceDocument>(120);
        for (var i = 0; i < 120; i++)
        {
            seed.Add(new InsuranceDocument
            {
                FileName = $"doc_{i:0000}.pdf",
                Sha256Hash = $"hash_{i:0000}",
                TeamId = teams[i % teams.Length],
                Category = categories[i % categories.Length],
                ComplianceStatus = compliances[i % compliances.Length],
                Status = statuses[i % statuses.Length],
                ReviewDecision = decisions[i % decisions.Length],
                DataLeftNetwork = i % 7 == 0
            });
        }

        await using (var seedDb = fixture.CreateContext())
        {
            seedDb.Documents.AddRange(seed);
            await seedDb.SaveChangesAsync();
        }

        // Full table query
        var fullInterceptor = new CountingCommandInterceptor();
        await using (var db = fixture.CreateContext(fullInterceptor))
        {
            var summary = await DocumentQueries.GetDashboardSummaryAsync(db.Documents.AsNoTracking());
            Assert.Equal(2, fullInterceptor.Commands.Count);
            AssertSummaryEqual(ComputeLegacySummary(seed), summary);
        }

        // TeamId-filtered query (populated team)
        var teamInterceptor = new CountingCommandInterceptor();
        await using (var db = fixture.CreateContext(teamInterceptor))
        {
            var summary = await DocumentQueries.GetDashboardSummaryAsync(
                db.Documents.AsNoTracking().Where(d => d.TeamId == "team-beta"));
            Assert.Equal(2, teamInterceptor.Commands.Count);
            AssertSummaryEqual(ComputeLegacySummary(seed.Where(d => d.TeamId == "team-beta").ToList()), summary);
        }

        // TeamId-filtered query (empty team)
        var emptyTeamInterceptor = new CountingCommandInterceptor();
        await using (var db = fixture.CreateContext(emptyTeamInterceptor))
        {
            var summary = await DocumentQueries.GetDashboardSummaryAsync(
                db.Documents.AsNoTracking().Where(d => d.TeamId == "team-empty"));
            Assert.InRange(emptyTeamInterceptor.Commands.Count, 1, 2);
            AssertSummaryEqual(ComputeLegacySummary([]), summary);
        }
    }

    [Fact]
    public void DashboardIndexesAndNpgsqlTranslation_AreConfiguredCorrectly()
    {
        var npgsqlOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=mes_localllm_test;Username=test;Password=test")
            .Options;

        using var db = new AppDbContext(npgsqlOptions);

        // Verify composite indexes exist on InsuranceDocument model
        var entityType = db.Model.FindEntityType(typeof(InsuranceDocument));
        Assert.NotNull(entityType);

        var indexPropertySets = entityType.GetIndexes()
            .Select(i => i.Properties.Select(p => p.Name).ToArray())
            .ToList();

        Assert.Contains(indexPropertySets, cols => cols.SequenceEqual(["TeamId", "Category"]));
        Assert.Contains(indexPropertySets, cols => cols.SequenceEqual(["TeamId", "DataLeftNetwork", "ComplianceStatus", "Status", "ReviewDecision"]));
        Assert.Contains(indexPropertySets, cols => cols.SequenceEqual(["Status", "ReviewDecision"]));

        // Verify Npgsql translates the consolidated conditional aggregation query cleanly to SQL
        var sql = db.Documents.AsNoTracking()
            .Where(d => d.TeamId == "team-alpha")
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Total = g.Count(),
                LocalOnly = g.Count(d => !d.DataLeftNetwork),
                FrontierEscalated = g.Count(d => d.DataLeftNetwork),
                Compliant = g.Count(d => d.ComplianceStatus == ComplianceStatus.Compliant),
                Flagged = g.Count(d =>
                    d.ComplianceStatus == ComplianceStatus.NeedsReview ||
                    d.ComplianceStatus == ComplianceStatus.NonCompliant),
                PendingReview = g.Count(d =>
                    d.Status == ProcessingStatus.Completed &&
                    d.ReviewDecision == ReviewDecision.Pending)
            })
            .ToQueryString();

        Assert.Contains("insurance_documents", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("count(*)", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("FILTER (WHERE", sql, StringComparison.OrdinalIgnoreCase);
    }
}
