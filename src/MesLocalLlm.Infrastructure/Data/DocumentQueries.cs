using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;

namespace MesLocalLlm.Infrastructure.Data;

/// <summary>
/// Shared EF Core query filters so dashboard counters and document lists always agree.
/// </summary>
public static class DocumentQueries
{
    /// <summary>
    /// Documents that finished processing and are still waiting for a person's decision.
    /// Used by both the dashboard counter and the review queue filter.
    /// </summary>
    public static IQueryable<InsuranceDocument> WhereAwaitingReview(this IQueryable<InsuranceDocument> query) =>
        query.Where(d => d.Status == ProcessingStatus.Completed && d.ReviewDecision == ReviewDecision.Pending);

    public static IQueryable<InsuranceDocument> WhereNotAwaitingReview(this IQueryable<InsuranceDocument> query) =>
        query.Where(d => d.Status != ProcessingStatus.Completed || d.ReviewDecision != ReviewDecision.Pending);
}
