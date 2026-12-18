using MesLocalLlm.Agents.Clients;
using MesLocalLlm.Agents.Workflows;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Core.Security;
using MesLocalLlm.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace MesLocalLlm.Tests;

/// <summary>
/// G2 &amp; G4 acceptance tests:
/// - G2: Zero external calls in LocalOnly; RedactedFrontier sends only allowlisted structured fields
///   (no raw PDF text, free notes, or person names); unapproved or changed content/policy is rejected.
/// - G4: External timeout is never counted as local and never shown as succeeded (DispatchedUncertain),
///   with requestId, model, and policy rule logged in audit events.
/// </summary>
public sealed class FrontierGovernanceTests
{
    private const string SensitiveText = """
        MESGUARD SIGORTA A.S. - SAGLIK PROVIZYON FORMU
        Police No: MSG-2026-S-551092 | Hasta: Zeynep Kaya | TCKN: 98765432109
        Serbest Not: Hasta bel fitigi ameliyati gecirmistir.
        Tahmini Tutar: 18.750 TL
        """;

    private const string ValidClassJson = """
        { "category": "HealthPreAuth", "confidence": 0.96, "policyNumber": "MSG-2026-S-551092", "claimNumber": null, "totalAmountTry": 18750, "summary": "Zeynep Kaya lumbar MRI request." }
        """;

    private const string ValidAuditJson = """
        { "complianceStatus": "NeedsReview", "riskLevel": "Medium", "findings": ["Sensitive health data"], "requiresFrontierEscalation": true, "auditSummary": "Needs review." }
        """;

    [Fact]
    public void G2_RedactedPreview_ExcludesRawPdfFreeNotesAndPersonNames_AndBlocksChangedDigestOrPolicy()
    {
        var doc = new InsuranceDocument
        {
            FileName = "health.pdf",
            ExtractedText = SensitiveText,
            Summary = "Zeynep Kaya lumbar MRI request.",
            ReviewNote = "Private adjuster note about Zeynep Kaya",
            PolicyNumber = "MSG-2026-S-551092",
            TotalAmountTry = 18750m,
            Category = DocumentCategory.HealthPreAuth,
            ComplianceStatus = ComplianceStatus.NeedsReview,
            RiskLevel = RiskLevel.Medium,
            PiiDetected = true
        };

        var settings = new SystemSettings
        {
            DefaultEgressPolicy = DataEgressPolicy.RedactedFrontier,
            FrontierEnabled = true,
            FrontierModel = "gpt-4o",
            FrontierApiKey = "sk-test-key-12345678",
            UpdatedAtUtc = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero)
        };

        var preview = FrontierEgressGovernance.BuildRedactedPreview(doc, settings, DataEgressPolicy.RedactedFrontier);

        // Allowlisted structured payload MUST NOT contain raw text, free notes, summary, or person names.
        Assert.Contains("MSG-2026-S-551092", preview.SerializedPayloadJson);
        Assert.DoesNotContain("Zeynep", preview.SerializedPayloadJson);
        Assert.DoesNotContain("98765432109", preview.SerializedPayloadJson);
        Assert.DoesNotContain("ameliyati", preview.SerializedPayloadJson);
        Assert.DoesNotContain("Private adjuster note", preview.SerializedPayloadJson);

        // Unapproved dispatch is blocked.
        Assert.False(FrontierEgressGovernance.VerifyBeforeDispatch(preview, settings, approval: null).Allowed);

        // Exact approval passes.
        var approval = new FrontierApprovalToken(preview.ContentDigest, preview.PolicyVersion, "admin", DateTimeOffset.UtcNow);
        Assert.True(FrontierEgressGovernance.VerifyBeforeDispatch(preview, settings, approval).Allowed);

        // Content change invalidates old approval digest.
        doc.TotalAmountTry = 25000m;
        var changedContentPreview = FrontierEgressGovernance.BuildRedactedPreview(doc, settings, DataEgressPolicy.RedactedFrontier);
        Assert.False(FrontierEgressGovernance.VerifyBeforeDispatch(changedContentPreview, settings, approval).Allowed);

        // Policy version change invalidates old approval.
        doc.TotalAmountTry = 18750m;
        settings.UpdatedAtUtc = settings.UpdatedAtUtc.AddMinutes(5);
        var changedPolicyPreview = FrontierEgressGovernance.BuildRedactedPreview(doc, settings, DataEgressPolicy.RedactedFrontier);
        Assert.False(FrontierEgressGovernance.VerifyBeforeDispatch(changedPolicyPreview, settings, approval).Allowed);
    }

    [Fact]
    public void G2_AllowFrontierPreview_IncludesRawTextInDigest_AndPreventsRedactedTokenReplay()
    {
        var doc = new InsuranceDocument
        {
            FileName = "health_allow.pdf",
            ExtractedText = SensitiveText,
            PolicyNumber = "MSG-2026-S-551092",
            TotalAmountTry = 18750m,
            Category = DocumentCategory.HealthPreAuth,
            ComplianceStatus = ComplianceStatus.NeedsReview,
            RiskLevel = RiskLevel.Medium,
            PiiDetected = true
        };

        var settings = new SystemSettings
        {
            DefaultEgressPolicy = DataEgressPolicy.AllowFrontier,
            FrontierEnabled = true,
            FrontierModel = "gpt-4o",
            FrontierApiKey = "sk-test-key-12345678",
            UpdatedAtUtc = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero)
        };

        var allowPreview = FrontierEgressGovernance.BuildPreview(doc, settings, DataEgressPolicy.AllowFrontier);
        var redactedPreview = FrontierEgressGovernance.BuildPreview(doc, settings, DataEgressPolicy.RedactedFrontier);

        Assert.Equal(DataEgressPolicy.AllowFrontier, allowPreview.EffectivePolicy);
        Assert.Equal(SensitiveText, allowPreview.RawText);
        Assert.Null(redactedPreview.RawText);
        Assert.NotEqual(redactedPreview.ContentDigest, allowPreview.ContentDigest);

        // A token approved for RedactedFrontier CANNOT authorize AllowFrontier dispatch.
        var redactedApproval = new FrontierApprovalToken(redactedPreview.ContentDigest, redactedPreview.PolicyVersion, "specialist", DateTimeOffset.UtcNow);
        Assert.False(FrontierEgressGovernance.VerifyBeforeDispatch(allowPreview, settings, redactedApproval).Allowed);

        // Exact AllowFrontier approval passes.
        var allowApproval = new FrontierApprovalToken(allowPreview.ContentDigest, allowPreview.PolicyVersion, "specialist", DateTimeOffset.UtcNow);
        Assert.True(FrontierEgressGovernance.VerifyBeforeDispatch(allowPreview, settings, allowApproval).Allowed);

        // Raw text mutation invalidates AllowFrontier digest.
        doc.ExtractedText = SensitiveText + "\nEk Not: Degistirildi.";
        var mutatedPreview = FrontierEgressGovernance.BuildPreview(doc, settings, DataEgressPolicy.AllowFrontier);
        Assert.False(FrontierEgressGovernance.VerifyBeforeDispatch(mutatedPreview, settings, allowApproval).Allowed);
    }

    [Theory]
    [InlineData(DataEgressPolicy.RedactedFrontier)]
    [InlineData(DataEgressPolicy.AllowFrontier)]
    public async Task G2_ProcessDocumentAsync_NeverDispatchesFrontierWithoutApproval_EvenWhenRequested(DataEgressPolicy defaultPolicy)
    {
        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();

        var doc = new InsuranceDocument
        {
            FileName = $"upload_{defaultPolicy}.pdf",
            Sha256Hash = $"g2-no-bypass-{defaultPolicy}",
            ExtractedText = SensitiveText,
            PageCount = 1,
            Status = ProcessingStatus.Queued
        };
        db.Documents.Add(doc);
        await db.SaveChangesAsync();

        var frontierCalls = 0;
        var (workflow, _) = CreateWorkflowWithSettings(
            db,
            localReplies: [ValidClassJson, ValidAuditJson],
            frontierHandler: _ =>
            {
                frontierCalls++;
                return """{ "deepAssessment": "Should never be called.", "recommendedAction": "None", "adjustedRiskLevel": "Low" }""";
            },
            defaultPolicy: defaultPolicy,
            frontierEnabled: true);

        var processed = await workflow.ProcessDocumentAsync(doc, requestFrontierEscalation: true, overridePolicy: null);

        Assert.Equal(0, frontierCalls);
        Assert.False(processed.DataLeftNetwork);
        Assert.False(processed.FrontierEscalationExecuted);
        Assert.True(processed.FrontierEscalationRecommended);
        Assert.Equal(ProcessingStatus.Completed, processed.Status);
        Assert.Equal(0, await db.AuditLogs.CountAsync(l => l.EventType == "FrontierTransferApproved"));
    }

    [Fact]
    public async Task G2_LocalOnlyMode_MakesZeroFrontierCalls_AndMarksBlockedByPolicy()
    {
        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();

        var doc = new InsuranceDocument
        {
            FileName = "local_only.pdf",
            Sha256Hash = "g2-local-hash",
            ExtractedText = SensitiveText,
            PageCount = 1,
            Status = ProcessingStatus.Queued
        };
        db.Documents.Add(doc);
        await db.SaveChangesAsync();

        var frontierCalls = 0;
        var (workflow, settings) = CreateWorkflowWithSettings(
            db,
            localReplies: [ValidClassJson, ValidAuditJson],
            frontierHandler: _ =>
            {
                frontierCalls++;
                return "{}";
            },
            defaultPolicy: DataEgressPolicy.LocalOnly,
            frontierEnabled: true);

        var processed = await workflow.ProcessDocumentAsync(doc, requestFrontierEscalation: true, overridePolicy: DataEgressPolicy.AllowFrontier);
        Assert.Equal(0, frontierCalls);
        Assert.False(processed.DataLeftNetwork);

        var preview = FrontierEgressGovernance.BuildPreview(processed, settings, DataEgressPolicy.AllowFrontier);
        var token = new FrontierApprovalToken(preview.ContentDigest, preview.PolicyVersion, "admin", DateTimeOffset.UtcNow);
        var escalation = await workflow.ExecuteApprovedFrontierEscalationAsync(processed, token, DataEgressPolicy.AllowFrontier);

        Assert.False(escalation.Approved);
        Assert.Equal(0, frontierCalls);
        Assert.False(processed.DataLeftNetwork);
        Assert.Equal(ExternalCallState.BlockedByPolicy, processed.ExternalCallState);
        Assert.Equal(0, await db.AuditLogs.CountAsync(l => l.EventType == "FrontierTransferApproved"));
    }

    [Fact]
    public async Task G2_RedactedFrontierDispatch_SendsOnlyAllowlistedPackage_NoRawTextOrName()
    {
        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();

        var doc = new InsuranceDocument
        {
            FileName = "redacted_dispatch.pdf",
            Sha256Hash = "g2-redact-hash",
            ExtractedText = SensitiveText,
            PageCount = 1,
            Status = ProcessingStatus.Queued
        };
        db.Documents.Add(doc);
        await db.SaveChangesAsync();

        string? capturedPrompt = null;
        var frontierCalls = 0;
        var (workflow, settings) = CreateWorkflowWithSettings(
            db,
            localReplies: [ValidClassJson, ValidAuditJson],
            frontierHandler: prompt =>
            {
                frontierCalls++;
                capturedPrompt = prompt;
                return """{ "deepAssessment": "Structured review complete.", "recommendedAction": "Verify policy limit.", "adjustedRiskLevel": "Medium" }""";
            },
            defaultPolicy: DataEgressPolicy.RedactedFrontier,
            frontierEnabled: true);

        // Step 1: Local ingestion only — zero external calls.
        var processed = await workflow.ProcessDocumentAsync(doc, requestFrontierEscalation: false, overridePolicy: DataEgressPolicy.RedactedFrontier);
        Assert.Equal(0, frontierCalls);
        Assert.False(processed.DataLeftNetwork);

        // Step 2: Explicit preview and digest-bound approval before dispatch.
        var preview = FrontierEgressGovernance.BuildPreview(processed, settings, DataEgressPolicy.RedactedFrontier);
        var token = new FrontierApprovalToken(preview.ContentDigest, preview.PolicyVersion, "specialist1", DateTimeOffset.UtcNow);
        var escalation = await workflow.ExecuteApprovedFrontierEscalationAsync(processed, token, DataEgressPolicy.RedactedFrontier);

        Assert.True(escalation.Approved);
        Assert.Equal(1, frontierCalls);
        Assert.NotNull(capturedPrompt);
        Assert.Contains("MSG-2026-S-551092", capturedPrompt);
        Assert.DoesNotContain("Zeynep", capturedPrompt);
        Assert.DoesNotContain("98765432109", capturedPrompt);
        Assert.DoesNotContain("ameliyati", capturedPrompt);
        Assert.Equal(ExternalCallState.Succeeded, processed.ExternalCallState);
        Assert.True(processed.DataLeftNetwork);
        Assert.True(processed.FrontierEscalationExecuted);
        Assert.False(string.IsNullOrWhiteSpace(processed.ExternalCallRequestId));
        Assert.Equal(1, await db.AuditLogs.CountAsync(l => l.DocumentId == doc.Id && l.EventType == "FrontierTransferApproved"));
    }

    [Fact]
    public async Task G2_AllowFrontierDispatch_RejectsStaleDigestOrPolicy_AndDispatchesAfterValidApproval()
    {
        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();

        var doc = new InsuranceDocument
        {
            FileName = "allow_dispatch.pdf",
            Sha256Hash = "g2-allow-hash",
            ExtractedText = SensitiveText,
            PageCount = 1,
            Status = ProcessingStatus.Queued
        };
        db.Documents.Add(doc);
        await db.SaveChangesAsync();

        var frontierCalls = 0;
        var (workflow, settings) = CreateWorkflowWithSettings(
            db,
            localReplies: [ValidClassJson, ValidAuditJson],
            frontierHandler: _ =>
            {
                frontierCalls++;
                return """{ "deepAssessment": "Full text review complete.", "recommendedAction": "Approve claim.", "adjustedRiskLevel": "Low" }""";
            },
            defaultPolicy: DataEgressPolicy.AllowFrontier,
            frontierEnabled: true);

        var processed = await workflow.ProcessDocumentAsync(doc, requestFrontierEscalation: false, overridePolicy: null);
        var preview = FrontierEgressGovernance.BuildPreview(processed, settings, DataEgressPolicy.AllowFrontier);

        // Stale digest rejected with 0 external calls.
        var badDigestToken = new FrontierApprovalToken("stale-digest", preview.PolicyVersion, "specialist1", DateTimeOffset.UtcNow);
        var staleDigestResult = await workflow.ExecuteApprovedFrontierEscalationAsync(processed, badDigestToken, DataEgressPolicy.AllowFrontier);
        Assert.False(staleDigestResult.Approved);
        Assert.Equal(0, frontierCalls);
        Assert.False(processed.DataLeftNetwork);

        // Outdated policy version rejected with 0 external calls.
        var badPolicyToken = new FrontierApprovalToken(preview.ContentDigest, "AllowFrontier:gpt-4o:0", "specialist1", DateTimeOffset.UtcNow);
        var stalePolicyResult = await workflow.ExecuteApprovedFrontierEscalationAsync(processed, badPolicyToken, DataEgressPolicy.AllowFrontier);
        Assert.False(stalePolicyResult.Approved);
        Assert.Equal(0, frontierCalls);
        Assert.False(processed.DataLeftNetwork);
        Assert.Equal(0, await db.AuditLogs.CountAsync(l => l.DocumentId == doc.Id && l.EventType == "FrontierTransferApproved"));

        // Valid digest + policy version dispatches and records FrontierTransferApproved.
        var validToken = new FrontierApprovalToken(preview.ContentDigest, preview.PolicyVersion, "specialist1", DateTimeOffset.UtcNow);
        var okResult = await workflow.ExecuteApprovedFrontierEscalationAsync(processed, validToken, DataEgressPolicy.AllowFrontier);
        Assert.True(okResult.Approved);
        Assert.Equal(1, frontierCalls);
        Assert.True(processed.DataLeftNetwork);
        Assert.True(processed.FrontierEscalationExecuted);
        Assert.Equal(ExternalCallState.Succeeded, processed.ExternalCallState);
        Assert.Equal(1, await db.AuditLogs.CountAsync(l => l.DocumentId == doc.Id && l.EventType == "FrontierTransferApproved"));
    }

    [Fact]
    public async Task G4_ExternalTimeout_IsNeverCountedAsLocal_AndNeverShownAsSucceeded()
    {
        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();

        var doc = new InsuranceDocument
        {
            FileName = "timeout_frontier.pdf",
            Sha256Hash = "g4-timeout-hash",
            ExtractedText = SensitiveText,
            PageCount = 1,
            Status = ProcessingStatus.Queued
        };
        db.Documents.Add(doc);
        await db.SaveChangesAsync();

        var (workflow, settings) = CreateWorkflowWithSettings(
            db,
            localReplies: [ValidClassJson, ValidAuditJson],
            frontierHandler: _ => throw new TimeoutException("Upstream Frontier API timed out after 30s."),
            defaultPolicy: DataEgressPolicy.RedactedFrontier,
            frontierEnabled: true);

        var processed = await workflow.ProcessDocumentAsync(doc, requestFrontierEscalation: false, overridePolicy: DataEgressPolicy.RedactedFrontier);
        var preview = FrontierEgressGovernance.BuildPreview(processed, settings, DataEgressPolicy.RedactedFrontier);
        var token = new FrontierApprovalToken(preview.ContentDigest, preview.PolicyVersion, "specialist1", DateTimeOffset.UtcNow);
        var escalation = await workflow.ExecuteApprovedFrontierEscalationAsync(processed, token, DataEgressPolicy.RedactedFrontier);

        Assert.True(escalation.Approved);

        // G4 invariants:
        Assert.True(processed.DataLeftNetwork); // Never counted as local!
        Assert.False(processed.FrontierEscalationExecuted); // Never shown as succeeded!
        Assert.Equal(ExternalCallState.DispatchedUncertain, processed.ExternalCallState);
        Assert.False(string.IsNullOrWhiteSpace(processed.ExternalCallRequestId));

        var logs = await db.AuditLogs.Where(l => l.DocumentId == doc.Id).ToListAsync();
        Assert.Single(logs, l => l.EventType == "FrontierTransferApproved");
        var attemptLog = Assert.Single(logs, l => l.EventType == "FrontierCallAttempted");
        var uncertainLog = Assert.Single(logs, l => l.EventType == "FrontierCallUncertain");
        Assert.Contains(processed.ExternalCallRequestId!, attemptLog.MetadataJson);
        Assert.Contains("gpt-4o", attemptLog.MetadataJson);
        Assert.Contains("RedactedFrontier", attemptLog.MetadataJson);
        Assert.Contains(processed.ExternalCallRequestId!, uncertainLog.MetadataJson);
    }

    private static (InsuranceDocumentWorkflow Workflow, SystemSettings Settings) CreateWorkflowWithSettings(
        MesLocalLlm.Infrastructure.Data.AppDbContext db,
        string[] localReplies,
        Func<string, string> frontierHandler,
        DataEgressPolicy defaultPolicy,
        bool frontierEnabled)
    {
        var settings = new SystemSettings
        {
            Id = 1,
            LocalLlmEndpoint = "http://localhost:11434/v1",
            LocalLlmModel = "mesguard-insurance-lora",
            FrontierEnabled = frontierEnabled,
            FrontierEndpoint = "https://api.openai.com/v1",
            FrontierModel = "gpt-4o",
            FrontierApiKey = frontierEnabled ? "sk-test-key-12345678" : null,
            DefaultEgressPolicy = defaultPolicy,
            UpdatedAtUtc = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero)
        };

        var workflow = new InsuranceDocumentWorkflow(
            db,
            new FixedSettings(settings),
            new TurkishPiiRedactor(),
            new DualFakeFactory(new QueueClient(localReplies), new CallbackClient(frontierHandler)),
            NullLogger<InsuranceDocumentWorkflow>.Instance);

        return (workflow, settings);
    }

    private sealed class FixedSettings(SystemSettings s) : ISettingsService
    {
        public Task<SystemSettings> GetSettingsAsync(CancellationToken ct = default) => Task.FromResult(s);
        public Task<SystemSettings> UpdateSettingsAsync(SystemSettings u, CancellationToken ct = default) => Task.FromResult(u);
    }

    private sealed class DualFakeFactory(IChatClient local, IChatClient frontier) : ILlmChatClientFactory
    {
        public IChatClient CreateLocalClient(SystemSettings settings) => local;
        public IChatClient CreateFrontierClient(SystemSettings settings) => frontier;
    }

    private sealed class QueueClient(IEnumerable<string> replies) : IChatClient
    {
        private readonly Queue<string> _q = new(replies);
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, CancellationToken ct = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, _q.Count > 0 ? _q.Dequeue() : "{}")));
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            var r = await GetResponseAsync(m, o, ct);
            yield return new ChatResponseUpdate(ChatRole.Assistant, r.Text);
        }
        public object? GetService(Type t, object? k = null) => null;
        public void Dispose() { }
    }

    private sealed class CallbackClient(Func<string, string> handler) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, CancellationToken ct = default)
        {
            var prompt = string.Join("\n", m.Select(x => x.Text));
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, handler(prompt))));
        }
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            var r = await GetResponseAsync(m, o, ct);
            yield return new ChatResponseUpdate(ChatRole.Assistant, r.Text);
        }
        public object? GetService(Type t, object? k = null) => null;
        public void Dispose() { }
    }
}
