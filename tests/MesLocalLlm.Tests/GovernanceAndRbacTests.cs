using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Security;

namespace MesLocalLlm.Tests;

/// <summary>
/// G1 acceptance tests: 2 synthetic teams x 3 roles access matrix,
/// plus four-eyes high-risk approval ensuring no user can give both approvals and both actors are preserved.
/// </summary>
public sealed class GovernanceAndRbacTests
{
    [Theory]
    // Specialist on Team Alpha
    [InlineData(UserRole.Specialist, "team-alpha", "team-alpha", true, true, false, false)]
    [InlineData(UserRole.Specialist, "team-alpha", "team-beta", false, false, false, false)]
    // Specialist on Team Beta
    [InlineData(UserRole.Specialist, "team-beta", "team-beta", true, true, false, false)]
    [InlineData(UserRole.Specialist, "team-beta", "team-alpha", false, false, false, false)]
    // Admin across both teams
    [InlineData(UserRole.Admin, "team-alpha", "team-alpha", true, true, true, true)]
    [InlineData(UserRole.Admin, "team-alpha", "team-beta", true, true, true, true)]
    // Auditor read-only across both teams
    [InlineData(UserRole.Auditor, "team-alpha", "team-alpha", true, false, false, true)]
    [InlineData(UserRole.Auditor, "team-alpha", "team-beta", true, false, false, true)]
    public void AccessMatrix_TwoTeamsThreeRoles_EnforcesSeparationOfDuties(
        UserRole role,
        string actorTeam,
        string resourceTeam,
        bool expectedRead,
        bool expectedWrite,
        bool expectedManagePolicy,
        bool expectedAuditRead)
    {
        var actor = new ActorContext("user1", role, actorTeam);

        Assert.Equal(expectedRead, AccessControlRules.CanReadResource(actor, resourceTeam));
        Assert.Equal(expectedWrite, AccessControlRules.CanWriteResource(actor, resourceTeam));
        Assert.Equal(expectedManagePolicy, AccessControlRules.CanManagePoliciesAndUsers(actor));
        Assert.Equal(expectedAuditRead, AccessControlRules.CanReadAuditLogs(actor));
    }

    [Fact]
    public void HighRiskDocument_RequiresTwoDistinctReviewers_AndPreservesBothActors()
    {
        var doc = new InsuranceDocument
        {
            FileName = "high_risk_claim.pdf",
            TeamId = "team-alpha",
            RiskLevel = RiskLevel.High,
            ComplianceStatus = ComplianceStatus.NonCompliant,
            Status = ProcessingStatus.Completed
        };

        var specialist1 = new ActorContext("ayse", UserRole.Specialist, "team-alpha");
        var specialist2 = new ActorContext("mehmet", UserRole.Specialist, "team-alpha");
        var otherTeamSpecialist = new ActorContext("can", UserRole.Specialist, "team-beta");
        var auditor = new ActorContext("denetci", UserRole.Auditor, "team-alpha");
        var now = DateTimeOffset.UtcNow;

        // Auditor and other-team specialist are denied.
        Assert.NotNull(AccessControlRules.ApplyDocumentApproval(doc, auditor, "Trying to approve", now).Error);
        Assert.NotNull(AccessControlRules.ApplyDocumentApproval(doc, otherTeamSpecialist, "Cross-team approve", now).Error);

        // First approval by ayse: recorded, awaits second reviewer.
        var first = AccessControlRules.ApplyDocumentApproval(doc, specialist1, "Verified invoice breakdown", now);
        Assert.Null(first.Error);
        Assert.True(first.AwaitingSecondReviewer);
        Assert.False(first.CompletedFinalApproval);
        Assert.Equal(ReviewDecision.Pending, doc.ReviewDecision);
        Assert.Equal("ayse", doc.FirstApprovedBy);

        // Same user (ayse) CANNOT provide the second approval.
        var selfSecond = AccessControlRules.ApplyDocumentApproval(doc, specialist1, "Approving myself", now.AddMinutes(1));
        Assert.NotNull(selfSecond.Error);
        Assert.False(selfSecond.CompletedFinalApproval);
        Assert.Equal(ReviewDecision.Pending, doc.ReviewDecision);

        // Distinct user (mehmet) grants second approval -> completes and preserves both actors.
        var second = AccessControlRules.ApplyDocumentApproval(doc, specialist2, "Second review confirmed", now.AddMinutes(2));
        Assert.Null(second.Error);
        Assert.True(second.CompletedFinalApproval);
        Assert.False(second.AwaitingSecondReviewer);
        Assert.Equal(ReviewDecision.Approved, doc.ReviewDecision);
        Assert.Equal("ayse", doc.FirstApprovedBy);
        Assert.Equal("mehmet", doc.ReviewedBy);
    }

    [Fact]
    public void MismatchedCase_RequiresTwoDistinctReviewers()
    {
        var reviewCase = new ReviewCase
        {
            Title = "Hasar Dosyasi",
            ScenarioId = "insurance.claim",
            TeamId = "team-alpha",
            ProcessingStatus = ProcessingStatus.Completed,
            EvaluationOutcome = RuleOutcome.Mismatch
        };

        var s1 = new ActorContext("expert1", UserRole.Specialist, "team-alpha");
        var s2 = new ActorContext("expert2", UserRole.Specialist, "team-alpha");
        var now = DateTimeOffset.UtcNow;

        var first = AccessControlRules.ApplyCaseApproval(reviewCase, s1, "First review", now);
        Assert.True(first.AwaitingSecondReviewer);
        Assert.Equal(ReviewDecision.Pending, reviewCase.ReviewDecision);

        var same = AccessControlRules.ApplyCaseApproval(reviewCase, s1, "Retry self", now);
        Assert.NotNull(same.Error);

        var second = AccessControlRules.ApplyCaseApproval(reviewCase, s2, "Second review", now);
        Assert.True(second.CompletedFinalApproval);
        Assert.Equal(ReviewDecision.Approved, reviewCase.ReviewDecision);
        Assert.Equal("expert1", reviewCase.FirstApprovedBy);
        Assert.Equal("expert2", reviewCase.ReviewedBy);
    }
}
