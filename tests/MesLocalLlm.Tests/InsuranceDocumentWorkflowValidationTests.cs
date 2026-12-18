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
/// H2 acceptance tests: invalid local model replies never yield Compliant, technical call success
/// is tracked separately from output validity, and invalid Frontier replies preserve existing high risk.
/// </summary>
public sealed class InsuranceDocumentWorkflowValidationTests
{
    private const string CleanPolicyText = """
        MESGUARD SIGORTA A.S. - GENISLETILMIS KASKO POLICESI
        Police No: MSG-2026-K-884120
        Tanzim Tarihi: 12.01.2026 | Vade: 12.01.2026 - 12.01.2027
        Teminat Limiti: 1.450.000 TL | Prim Tutari: 24.800 TL
        Onay Durumu: Elektronik Imzali ve Gecerli
        """;

    private const string ValidClassificationJson = """
        {
          "category": "Policy",
          "confidence": 0.96,
          "policyNumber": "MSG-2026-K-884120",
          "claimNumber": null,
          "totalAmountTry": 24800,
          "summary": "Valid motor insurance policy."
        }
        """;

    private const string ValidCompliantAuditJson = """
        {
          "complianceStatus": "Compliant",
          "riskLevel": "Low",
          "findings": ["Mandatory fields present"],
          "requiresFrontierEscalation": false,
          "auditSummary": "All required policy details are valid."
        }
        """;

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"category": "1", "confidence": 0.9, "summary": "Numeric category."}""")]
    [InlineData("""{"category": "Policy", "confidence": 1.4, "summary": "Out of range confidence."}""")]
    public async Task InvalidClassifierOutput_NeverProducesCompliant_AndSeparatesCallSuccessFromValidity(string invalidClassifierReply)
    {
        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();

        var doc = new InsuranceDocument
        {
            FileName = "kasko.pdf",
            Sha256Hash = "hash-class-invalid",
            ExtractedText = CleanPolicyText,
            PageCount = 1,
            Status = ProcessingStatus.Queued
        };
        db.Documents.Add(doc);
        await db.SaveChangesAsync();

        var workflow = CreateWorkflow(
            db,
            localReplies: [invalidClassifierReply, ValidCompliantAuditJson],
            frontierReplies: []);

        var processed = await workflow.ProcessDocumentAsync(doc, requestFrontierEscalation: false, overridePolicy: DataEgressPolicy.LocalOnly);

        Assert.Equal(ProcessingStatus.Completed, processed.Status);
        Assert.NotEqual(ComplianceStatus.Compliant, processed.ComplianceStatus);
        Assert.Equal(ComplianceStatus.NeedsReview, processed.ComplianceStatus);

        var steps = await db.AgentSteps.Where(s => s.InsuranceDocumentId == doc.Id).OrderBy(s => s.StepOrder).ToListAsync();
        Assert.Equal(2, steps.Count);
        Assert.True(steps[0].Succeeded);
        Assert.False(steps[0].OutputValid);
        Assert.False(string.IsNullOrWhiteSpace(steps[0].ValidationError));
        Assert.True(steps[1].Succeeded);
        Assert.True(steps[1].OutputValid);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"complianceStatus": "Compliant", "findings": [], "auditSummary": "Missing risk level."}""")]
    [InlineData("""{"complianceStatus": "Pending", "riskLevel": "Low", "findings": [], "auditSummary": "Pending verdict."}""")]
    [InlineData("""{"complianceStatus": "Compliant", "riskLevel": "999", "findings": [], "auditSummary": "Numeric risk."}""")]
    public async Task InvalidComplianceAuditOutput_NeverProducesCompliant_AndTriggersManualReview(string invalidAuditReply)
    {
        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();

        var doc = new InsuranceDocument
        {
            FileName = "kasko.pdf",
            Sha256Hash = "hash-audit-invalid",
            ExtractedText = CleanPolicyText,
            PageCount = 1,
            Status = ProcessingStatus.Queued
        };
        db.Documents.Add(doc);
        await db.SaveChangesAsync();

        var workflow = CreateWorkflow(
            db,
            localReplies: [ValidClassificationJson, invalidAuditReply],
            frontierReplies: []);

        var processed = await workflow.ProcessDocumentAsync(doc, requestFrontierEscalation: false, overridePolicy: DataEgressPolicy.LocalOnly);

        Assert.Equal(ProcessingStatus.Completed, processed.Status);
        Assert.NotEqual(ComplianceStatus.Compliant, processed.ComplianceStatus);
        Assert.Equal(ComplianceStatus.NeedsReview, processed.ComplianceStatus);
        Assert.True(processed.RiskLevel >= RiskLevel.Medium);

        var auditStep = await db.AgentSteps.SingleAsync(s => s.InsuranceDocumentId == doc.Id && s.StepOrder == 2);
        Assert.True(auditStep.Succeeded);
        Assert.False(auditStep.OutputValid);
        Assert.False(string.IsNullOrWhiteSpace(auditStep.ValidationError));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"deepAssessment": "Looks ok", "recommendedAction": "Approve", "adjustedRiskLevel": "999"}""")]
    [InlineData("""{"deepAssessment": "Looks ok", "recommendedAction": "Approve", "adjustedRiskLevel": 0}""")]
    public async Task InvalidFrontierOutput_PreservesExistingHighRisk(string invalidFrontierReply)
    {
        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();

        var doc = new InsuranceDocument
        {
            FileName = "eksper_high_risk.pdf",
            Sha256Hash = "hash-frontier-invalid",
            ExtractedText = CleanPolicyText,
            PageCount = 1,
            Status = ProcessingStatus.Queued
        };
        db.Documents.Add(doc);
        await db.SaveChangesAsync();

        const string highRiskAudit = """
            {
              "complianceStatus": "NonCompliant",
              "riskLevel": "High",
              "findings": ["Suspicious claim discrepancy detected"],
              "requiresFrontierEscalation": true,
              "auditSummary": "High risk anomaly detected locally."
            }
            """;

        var (workflow, settings) = CreateWorkflowWithSettings(
            db,
            localReplies: [ValidClassificationJson, highRiskAudit],
            frontierReplies: [invalidFrontierReply],
            defaultPolicy: DataEgressPolicy.AllowFrontier,
            frontierEnabled: true);

        var processed = await workflow.ProcessDocumentAsync(doc, requestFrontierEscalation: false, overridePolicy: DataEgressPolicy.AllowFrontier);
        var preview = FrontierEgressGovernance.BuildPreview(processed, settings, DataEgressPolicy.AllowFrontier);
        var approval = new FrontierApprovalToken(preview.ContentDigest, preview.PolicyVersion, "specialist1", DateTimeOffset.UtcNow);
        var escalation = await workflow.ExecuteApprovedFrontierEscalationAsync(processed, approval, DataEgressPolicy.AllowFrontier);

        Assert.True(escalation.Approved);
        Assert.Equal(ProcessingStatus.Completed, processed.Status);
        Assert.Equal(RiskLevel.High, processed.RiskLevel);
        Assert.Equal(ComplianceStatus.NonCompliant, processed.ComplianceStatus);
        Assert.False(processed.FrontierEscalationExecuted);

        var frontierStep = await db.AgentSteps.SingleAsync(s => s.InsuranceDocumentId == doc.Id && s.StepOrder == 3);
        Assert.True(frontierStep.Succeeded);
        Assert.False(frontierStep.OutputValid);
        Assert.False(string.IsNullOrWhiteSpace(frontierStep.ValidationError));
    }

    [Fact]
    public async Task ValidLocalResponses_ProduceCompliantAndValidStepFlags()
    {
        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();

        var doc = new InsuranceDocument
        {
            FileName = "valid_policy.pdf",
            Sha256Hash = "hash-valid",
            ExtractedText = CleanPolicyText,
            PageCount = 1,
            Status = ProcessingStatus.Queued
        };
        db.Documents.Add(doc);
        await db.SaveChangesAsync();

        var workflow = CreateWorkflow(
            db,
            localReplies: [ValidClassificationJson, ValidCompliantAuditJson],
            frontierReplies: []);

        var processed = await workflow.ProcessDocumentAsync(doc, requestFrontierEscalation: false, overridePolicy: DataEgressPolicy.LocalOnly);

        Assert.Equal(ProcessingStatus.Completed, processed.Status);
        Assert.Equal(DocumentCategory.Policy, processed.Category);
        Assert.Equal(ComplianceStatus.Compliant, processed.ComplianceStatus);
        Assert.Equal(RiskLevel.Low, processed.RiskLevel);

        var steps = await db.AgentSteps.Where(s => s.InsuranceDocumentId == doc.Id).ToListAsync();
        Assert.Equal(2, steps.Count);
        Assert.All(steps, s =>
        {
            Assert.True(s.Succeeded);
            Assert.True(s.OutputValid);
            Assert.Null(s.ValidationError);
        });
    }

    private static InsuranceDocumentWorkflow CreateWorkflow(
        MesLocalLlm.Infrastructure.Data.AppDbContext db,
        string[] localReplies,
        string[] frontierReplies,
        DataEgressPolicy defaultPolicy = DataEgressPolicy.LocalOnly,
        bool frontierEnabled = false) =>
        CreateWorkflowWithSettings(db, localReplies, frontierReplies, defaultPolicy, frontierEnabled).Workflow;

    private static (InsuranceDocumentWorkflow Workflow, SystemSettings Settings) CreateWorkflowWithSettings(
        MesLocalLlm.Infrastructure.Data.AppDbContext db,
        string[] localReplies,
        string[] frontierReplies,
        DataEgressPolicy defaultPolicy = DataEgressPolicy.LocalOnly,
        bool frontierEnabled = false)
    {
        var settings = new SystemSettings
        {
            Id = 1,
            LocalLlmEndpoint = "http://localhost:11434/v1",
            LocalLlmModel = "mesguard-insurance-lora",
            FrontierEnabled = frontierEnabled,
            FrontierEndpoint = "https://api.openai.com/v1",
            FrontierModel = "gpt-4o",
            FrontierApiKey = frontierEnabled ? "test-api-key-12345678" : null,
            DefaultEgressPolicy = defaultPolicy,
            UpdatedAtUtc = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero)
        };

        var factory = new FakeChatClientFactory(
            new ScriptedChatClient(localReplies),
            new ScriptedChatClient(frontierReplies));

        var workflow = new InsuranceDocumentWorkflow(
            db,
            new FixedSettingsService(settings),
            new TurkishPiiRedactor(),
            factory,
            NullLogger<InsuranceDocumentWorkflow>.Instance);

        return (workflow, settings);
    }

    private sealed class FixedSettingsService(SystemSettings settings) : ISettingsService
    {
        public Task<SystemSettings> GetSettingsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(settings);

        public Task<SystemSettings> UpdateSettingsAsync(SystemSettings updated, CancellationToken cancellationToken = default) =>
            Task.FromResult(updated);
    }

    private sealed class FakeChatClientFactory(IChatClient local, IChatClient frontier) : ILlmChatClientFactory
    {
        public IChatClient CreateLocalClient(SystemSettings settings) => local;
        public IChatClient CreateFrontierClient(SystemSettings settings) => frontier;
    }

    private sealed class ScriptedChatClient(IEnumerable<string> replies) : IChatClient
    {
        private readonly Queue<string> _replies = new(replies);

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var next = _replies.Count > 0 ? _replies.Dequeue() : "{}";
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, next)));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var reply = await GetResponseAsync(messages, options, cancellationToken);
            yield return new ChatResponseUpdate(ChatRole.Assistant, reply.Text);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }
}
