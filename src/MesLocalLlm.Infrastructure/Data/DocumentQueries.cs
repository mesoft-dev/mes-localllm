using MesLocalLlm.Core.DTOs;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using Microsoft.EntityFrameworkCore;

namespace MesLocalLlm.Infrastructure.Data;

/// <summary>
/// Shared EF Core query filters and SQL-side aggregations so dashboard counters,
/// review queues, and large datasets stay consistent and O(1) in memory (H1 + T4).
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

    /// <summary>
    /// Computes dashboard KPIs directly in SQL without loading document rows into memory (T4).
    /// </summary>
    public static async Task<DashboardSummaryDto> GetDashboardSummaryAsync(
        IQueryable<InsuranceDocument> baseQuery,
        CancellationToken cancellationToken = default)
    {
        var total = await baseQuery.CountAsync(cancellationToken);
        var localOnly = await baseQuery.CountAsync(d => !d.DataLeftNetwork, cancellationToken);
        var frontierEscalated = await baseQuery.CountAsync(d => d.DataLeftNetwork, cancellationToken);
        var compliant = await baseQuery.CountAsync(d => d.ComplianceStatus == ComplianceStatus.Compliant, cancellationToken);
        var flagged = await baseQuery.CountAsync(
            d => d.ComplianceStatus == ComplianceStatus.NeedsReview || d.ComplianceStatus == ComplianceStatus.NonCompliant,
            cancellationToken);
        var pendingReview = await baseQuery.WhereAwaitingReview().CountAsync(cancellationToken);

        var zeroEgressPct = total == 0 ? 100.0 : Math.Round((double)localOnly / total * 100.0, 1);

        var grouped = await baseQuery
            .GroupBy(d => d.Category)
            .Select(g => new { Category = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var breakdown = grouped.ToDictionary(x => x.Category.ToString(), x => x.Count);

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
}
