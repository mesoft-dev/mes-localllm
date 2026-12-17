using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;

namespace MesLocalLlm.Core.Security;

public sealed record ActorContext(string Username, UserRole Role, string TeamId);

public sealed record DualApprovalOutcome(
    bool CompletedFinalApproval,
    bool AwaitingSecondReviewer,
    string? Error);

/// <summary>
/// Centralized separation-of-duties (RBAC), team scoping, and four-eyes high-risk approval rules (G1).
/// </summary>
public static class AccessControlRules
{
    public static bool CanReadResource(ActorContext actor, string resourceTeamId) =>
        actor.Role is UserRole.Admin or UserRole.Auditor ||
        string.Equals(actor.TeamId, resourceTeamId, StringComparison.OrdinalIgnoreCase);

    public static bool CanWriteResource(ActorContext actor, string resourceTeamId) =>
        actor.Role == UserRole.Admin ||
        (actor.Role == UserRole.Specialist &&
         string.Equals(actor.TeamId, resourceTeamId, StringComparison.OrdinalIgnoreCase));

    public static bool CanManagePoliciesAndUsers(ActorContext actor) =>
        actor.Role == UserRole.Admin;

    public static bool CanReadAuditLogs(ActorContext actor) =>
        actor.Role is UserRole.Admin or UserRole.Auditor;

    public static bool RequiresDualApproval(RiskLevel riskLevel, ComplianceStatus complianceStatus) =>
        riskLevel >= RiskLevel.High || complianceStatus == ComplianceStatus.NonCompliant;

    public static bool RequiresDualApproval(RuleOutcome evaluationOutcome) =>
        evaluationOutcome == RuleOutcome.Mismatch;

    /// <summary>
    /// Applies single or four-eyes dual approval to an InsuranceDocument.
    /// The same user can NEVER grant both approvals on a high-risk document.
    /// </summary>
    public static DualApprovalOutcome ApplyDocumentApproval(
        InsuranceDocument document,
        ActorContext actor,
        string? note,
        DateTimeOffset nowUtc)
    {
        if (!CanWriteResource(actor, document.TeamId))
        {
            return new DualApprovalOutcome(false, false, "You do not have permission to review this team's document.");
        }

        if (!RequiresDualApproval(document.RiskLevel, document.ComplianceStatus))
        {
            document.ReviewDecision = ReviewDecision.Approved;
            document.ReviewedBy = actor.Username;
            document.ReviewedAtUtc = nowUtc;
            document.ReviewNote = note;
            return new DualApprovalOutcome(true, false, null);
        }

        // Four-eyes rule: first approval records FirstApprovedBy and waits for a second distinct reviewer.
        if (string.IsNullOrWhiteSpace(document.FirstApprovedBy))
        {
            document.FirstApprovedBy = actor.Username;
            document.FirstApprovedAtUtc = nowUtc;
            document.FirstApprovalNote = note;
            document.ReviewDecision = ReviewDecision.Pending;
            return new DualApprovalOutcome(false, true, null);
        }

        if (string.Equals(document.FirstApprovedBy, actor.Username, StringComparison.OrdinalIgnoreCase))
        {
            return new DualApprovalOutcome(
                false,
                true,
                "High-risk approval requires a second reviewer. The same user cannot give both approvals.");
        }

        document.ReviewDecision = ReviewDecision.Approved;
        document.ReviewedBy = actor.Username;
        document.ReviewedAtUtc = nowUtc;
        document.ReviewNote = note;
        return new DualApprovalOutcome(true, false, null);
    }

    /// <summary>
    /// Applies single or four-eyes dual approval to a ReviewCase.
    /// </summary>
    public static DualApprovalOutcome ApplyCaseApproval(
        ReviewCase reviewCase,
        ActorContext actor,
        string? note,
        DateTimeOffset nowUtc)
    {
        if (!CanWriteResource(actor, reviewCase.TeamId))
        {
            return new DualApprovalOutcome(false, false, "You do not have permission to review this team's case.");
        }

        if (!RequiresDualApproval(reviewCase.EvaluationOutcome))
        {
            reviewCase.ReviewDecision = ReviewDecision.Approved;
            reviewCase.ReviewedBy = actor.Username;
            reviewCase.ReviewedAtUtc = nowUtc;
            reviewCase.ReviewNote = note;
            return new DualApprovalOutcome(true, false, null);
        }

        if (string.IsNullOrWhiteSpace(reviewCase.FirstApprovedBy))
        {
            reviewCase.FirstApprovedBy = actor.Username;
            reviewCase.FirstApprovedAtUtc = nowUtc;
            reviewCase.FirstApprovalNote = note;
            reviewCase.ReviewDecision = ReviewDecision.Pending;
            return new DualApprovalOutcome(false, true, null);
        }

        if (string.Equals(reviewCase.FirstApprovedBy, actor.Username, StringComparison.OrdinalIgnoreCase))
        {
            return new DualApprovalOutcome(
                false,
                true,
                "Approving a case with mismatches requires a second reviewer. The same user cannot give both approvals.");
        }

        reviewCase.ReviewDecision = ReviewDecision.Approved;
        reviewCase.ReviewedBy = actor.Username;
        reviewCase.ReviewedAtUtc = nowUtc;
        reviewCase.ReviewNote = note;
        return new DualApprovalOutcome(true, false, null);
    }
}
