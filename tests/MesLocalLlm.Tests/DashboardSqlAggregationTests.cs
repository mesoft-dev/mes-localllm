using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MesLocalLlm.Tests;

/// <summary>
/// T4 acceptance tests: SQL-side dashboard aggregations produce exact parity with the
/// legacy in-memory calculation across 1,000 synthetic rows without materializing row data.
/// </summary>
public sealed class DashboardSqlAggregationTests
{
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
}
