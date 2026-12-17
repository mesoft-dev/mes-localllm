using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MesLocalLlm.Tests;

/// <summary>
/// H1 acceptance tests: dashboard counter and review queue share the exact same query,
/// returning only Completed + Pending documents, and both drop to 0 after approval.
/// </summary>
public sealed class ReviewQueueConsistencyTests
{
    [Fact]
    public async Task AwaitingReviewQuery_MatchesDashboardCounter_AndResetsAfterApproval()
    {
        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();

        var queued = new InsuranceDocument
        {
            FileName = "queued.pdf",
            Sha256Hash = "h1",
            Status = ProcessingStatus.Queued,
            ReviewDecision = ReviewDecision.Pending
        };
        var processing = new InsuranceDocument
        {
            FileName = "processing.pdf",
            Sha256Hash = "h2",
            Status = ProcessingStatus.Processing,
            ReviewDecision = ReviewDecision.Pending
        };
        var failed = new InsuranceDocument
        {
            FileName = "failed.pdf",
            Sha256Hash = "h3",
            Status = ProcessingStatus.Failed,
            ReviewDecision = ReviewDecision.Pending
        };
        var completedPending = new InsuranceDocument
        {
            FileName = "completed_pending.pdf",
            Sha256Hash = "h4",
            Status = ProcessingStatus.Completed,
            ReviewDecision = ReviewDecision.Pending
        };
        var completedApproved = new InsuranceDocument
        {
            FileName = "completed_approved.pdf",
            Sha256Hash = "h5",
            Status = ProcessingStatus.Completed,
            ReviewDecision = ReviewDecision.Approved,
            ReviewedBy = "expert",
            ReviewedAtUtc = DateTimeOffset.UtcNow
        };

        db.Documents.AddRange(queued, processing, failed, completedPending, completedApproved);
        await db.SaveChangesAsync();

        var counter = await db.Documents.AsNoTracking().WhereAwaitingReview().CountAsync();
        var queueItems = await db.Documents.AsNoTracking().WhereAwaitingReview().ToListAsync();

        Assert.Equal(1, counter);
        Assert.Single(queueItems);
        Assert.Equal(completedPending.Id, queueItems[0].Id);

        // Failed documents remain reachable via the processing status filter.
        var failedItems = await db.Documents
            .AsNoTracking()
            .Where(d => d.Status == ProcessingStatus.Failed)
            .ToListAsync();
        Assert.Single(failedItems);
        Assert.Equal(failed.Id, failedItems[0].Id);

        // Approving the completed/pending document drops both counter and queue list to 0.
        completedPending.ReviewDecision = ReviewDecision.Approved;
        completedPending.ReviewedBy = "expert";
        completedPending.ReviewedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();

        Assert.Equal(0, await db.Documents.AsNoTracking().WhereAwaitingReview().CountAsync());
        Assert.Empty(await db.Documents.AsNoTracking().WhereAwaitingReview().ToListAsync());
    }
}
