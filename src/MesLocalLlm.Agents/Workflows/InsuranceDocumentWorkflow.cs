using System.Diagnostics;
using System.Text.Json;
using MesLocalLlm.Agents.Clients;
using MesLocalLlm.Agents.Models;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Infrastructure.Data;
using Microsoft.Agents.AI;
using Microsoft.Extensions.Logging;

namespace MesLocalLlm.Agents.Workflows;

/// <summary>
/// Orchestrates the multi-agent insurance document pipeline using Microsoft Agent Framework (ChatClientAgent).
/// Default flow runs 100% on-premise with the LoRA fine-tuned local model (zero data egress).
/// Optional Frontier escalation is strictly governed by DataEgressPolicy and Turkish KVKK PII redaction.
/// </summary>
public sealed class InsuranceDocumentWorkflow(
    AppDbContext dbContext,
    ISettingsService settingsService,
    IPiiRedactor piiRedactor,
    LlmChatClientFactory clientFactory,
    ILogger<InsuranceDocumentWorkflow> logger) : IInsuranceAgentWorkflow
{
    private const string ClassifierInstructions = """
        You are the Document Classification Agent for MesGuard Sigorta A.S. (Turkish insurance).
        Analyze the extracted PDF text and return ONLY valid JSON matching this schema:
        {
          "category": "Policy | ClaimReport | DamageAssessment | RepairInvoice | HealthPreAuth | DisputeAppeal | Unknown",
          "confidence": 0.0 to 1.0,
          "policyNumber": "string or null",
          "claimNumber": "string or null",
          "totalAmountTry": number or null,
          "summary": "concise 1-2 sentence summary in English"
        }
        Never hallucinate policy or claim numbers. Return strictly JSON with no extra prose.
        """;

    private const string ComplianceAuditorInstructions = """
        You are the Insurance Compliance & Fraud Audit Agent for MesGuard Sigorta A.S.
        Inspect the Turkish insurance document and the prior classification result.
        Check for:
        - Missing mandatory fields (policy number, VKN/tax ID on invoices, adjuster/insured signature)
        - Claimed amount exceeding policy coverage limit or mismatched with incident severity
        - Sensitive health/PII data (TCKN, IBAN) requiring strict local handling
        - Complex multi-clause legal/coverage disputes that may benefit from advanced Frontier reasoning
        Return ONLY valid JSON matching this schema:
        {
          "complianceStatus": "Compliant | NeedsReview | NonCompliant",
          "riskLevel": "Low | Medium | High | Critical",
          "findings": ["finding 1", "finding 2"],
          "requiresFrontierEscalation": true or false,
          "auditSummary": "concise audit conclusion in English"
        }
        """;

    private const string FrontierSpecialistInstructions = """
        You are a Senior Insurance Claims & Legal Underwriting Specialist (Frontier Escalation Agent).
        You are invoked ONLY when the local on-premise agent flags a complex dispute, high-risk anomaly,
        or multi-clause coverage conflict. Provide a structured deep assessment in valid JSON:
        {
          "deepAssessment": "detailed analytical review",
          "recommendedAction": "concrete next step for the claims team",
          "adjustedRiskLevel": "Low | Medium | High | Critical"
        }
        """;

    public async Task<InsuranceDocument> ProcessDocumentAsync(
        InsuranceDocument document,
        bool requestFrontierEscalation,
        DataEgressPolicy? overridePolicy,
        CancellationToken cancellationToken = default)
    {
        var settings = await settingsService.GetSettingsAsync(cancellationToken);
        var appliedPolicy = overridePolicy ?? settings.DefaultEgressPolicy;

        document.Status = ProcessingStatus.Processing;
        document.AppliedEgressPolicy = appliedPolicy;
        document.DataLeftNetwork = false;

        // Detect PII locally (zero egress) so we know whether sensitive KVKK fields exist
        var piiResult = piiRedactor.Redact(document.ExtractedText);
        document.PiiDetected = piiResult.RedactedCount > 0;
        document.PiiRedactedCount = piiResult.RedactedCount;

        AddAuditLog(document.Id, "WorkflowStarted", "Info",
            $"Started Microsoft Agent Framework pipeline for '{document.FileName}' with policy '{appliedPolicy}'.",
            dataLeftNetwork: false,
            new { appliedPolicy = appliedPolicy.ToString(), piiDetected = document.PiiDetected, piiTypes = piiResult.DetectedTypes });

        await dbContext.SaveChangesAsync(cancellationToken);

        try
        {
            var localChatClient = clientFactory.CreateLocalClient(settings);

            // Agent 1: Local Classification & Extraction Agent (100% Local, Zero Data Egress)
            var classifierAgent = new ChatClientAgent(
                localChatClient,
                instructions: ClassifierInstructions,
                name: "LocalClassifierAgent");

            var classificationPrompt = $"File: {document.FileName}\n\nDocument Text:\n{document.ExtractedText}";
            var (classStep, classRaw) = await ExecuteAgentStepAsync(
                document.Id,
                stepOrder: 1,
                agent: classifierAgent,
                prompt: classificationPrompt,
                target: ModelExecutionTarget.LocalLlm,
                modelName: settings.LocalLlmModel,
                dataLeftNetwork: false,
                cancellationToken);

            document.AgentSteps.Add(classStep);

            var classOutput = AgentJsonParser.TryParse<ClassificationAgentOutput>(classRaw);
            if (classOutput is not null)
            {
                document.Category = Enum.TryParse<DocumentCategory>(classOutput.Category, true, out var cat)
                    ? cat
                    : DocumentCategory.Unknown;
                document.ClassificationConfidence = Math.Clamp(classOutput.Confidence, 0, 1);
                document.PolicyNumber = classOutput.PolicyNumber;
                document.ClaimNumber = classOutput.ClaimNumber;
                document.TotalAmountTry = classOutput.TotalAmountTry;
                document.Summary = classOutput.Summary;
            }

            // Agent 2: Local Compliance & Audit Agent (100% Local, Zero Data Egress)
            var auditorAgent = new ChatClientAgent(
                localChatClient,
                instructions: ComplianceAuditorInstructions,
                name: "LocalComplianceAuditorAgent");

            var auditPrompt = $"""
                Prior Classification JSON:
                {classRaw}

                Document Text:
                {document.ExtractedText}
                """;

            var (auditStep, auditRaw) = await ExecuteAgentStepAsync(
                document.Id,
                stepOrder: 2,
                agent: auditorAgent,
                prompt: auditPrompt,
                target: ModelExecutionTarget.LocalLlm,
                modelName: settings.LocalLlmModel,
                dataLeftNetwork: false,
                cancellationToken);

            document.AgentSteps.Add(auditStep);

            var auditOutput = AgentJsonParser.TryParse<ComplianceAuditAgentOutput>(auditRaw);
            if (auditOutput is not null)
            {
                document.ComplianceStatus = Enum.TryParse<ComplianceStatus>(auditOutput.ComplianceStatus, true, out var status)
                    ? status
                    : ComplianceStatus.NeedsReview;
                document.RiskLevel = Enum.TryParse<RiskLevel>(auditOutput.RiskLevel, true, out var risk)
                    ? risk
                    : RiskLevel.Medium;
                document.FindingsJson = JsonSerializer.Serialize(auditOutput.Findings ?? []);
                document.FrontierEscalationRecommended = auditOutput.RequiresFrontierEscalation;
                if (string.IsNullOrWhiteSpace(document.Summary))
                {
                    document.Summary = auditOutput.AuditSummary;
                }
            }

            // Agent 3 (Optional): Frontier Escalation Agent (Strictly Governed by DataEgressPolicy)
            var shouldAttemptFrontier = requestFrontierEscalation ||
                                        (document.FrontierEscalationRecommended && appliedPolicy != DataEgressPolicy.LocalOnly);

            if (shouldAttemptFrontier)
            {
                await TryExecuteFrontierEscalationAsync(
                    document,
                    settings,
                    appliedPolicy,
                    piiResult.RedactedText,
                    auditRaw,
                    cancellationToken);
            }

            document.Status = ProcessingStatus.Completed;
            document.ProcessedAtUtc = DateTimeOffset.UtcNow;

            AddAuditLog(document.Id, "WorkflowCompleted", "Info",
                $"Completed processing '{document.FileName}'. Category={document.Category}, Compliance={document.ComplianceStatus}, DataLeftNetwork={document.DataLeftNetwork}.",
                dataLeftNetwork: document.DataLeftNetwork,
                new
                {
                    category = document.Category.ToString(),
                    compliance = document.ComplianceStatus.ToString(),
                    risk = document.RiskLevel.ToString(),
                    frontierExecuted = document.FrontierEscalationExecuted
                });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Workflow failed for document {DocumentId}", document.Id);
            document.Status = ProcessingStatus.Failed;
            document.ProcessedAtUtc = DateTimeOffset.UtcNow;
            document.Summary = $"Processing failed: {ex.Message}";

            AddAuditLog(document.Id, "WorkflowFailed", "Error",
                $"Pipeline failed for '{document.FileName}': {ex.Message}",
                dataLeftNetwork: document.DataLeftNetwork,
                new { error = ex.Message });
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return document;
    }

    private async Task TryExecuteFrontierEscalationAsync(
        InsuranceDocument document,
        SystemSettings settings,
        DataEgressPolicy appliedPolicy,
        string redactedText,
        string localAuditRaw,
        CancellationToken cancellationToken)
    {
        if (appliedPolicy == DataEgressPolicy.LocalOnly)
        {
            AddAuditLog(document.Id, "FrontierEscalationBlocked", "Warning",
                "Frontier escalation was requested/recommended but BLOCKED by LocalOnly data-egress policy. Zero data left the network.",
                dataLeftNetwork: false,
                new { policy = appliedPolicy.ToString() });
            return;
        }

        if (!settings.FrontierEnabled || string.IsNullOrWhiteSpace(settings.FrontierApiKey))
        {
            AddAuditLog(document.Id, "FrontierEscalationSkipped", "Warning",
                "Frontier escalation skipped because Frontier LLM is disabled or API key is not configured.",
                dataLeftNetwork: false,
                new { frontierEnabled = settings.FrontierEnabled });
            return;
        }

        var payloadText = appliedPolicy == DataEgressPolicy.RedactedFrontier
            ? redactedText
            : document.ExtractedText;

        var frontierClient = clientFactory.CreateFrontierClient(settings);
        var frontierAgent = new ChatClientAgent(
            frontierClient,
            instructions: FrontierSpecialistInstructions,
            name: "FrontierSpecialistAgent");

        var frontierPrompt = $"""
            Egress Mode: {appliedPolicy}
            Local Audit Result:
            {localAuditRaw}

            Document Content:
            {payloadText}
            """;

        var (frontierStep, frontierRaw) = await ExecuteAgentStepAsync(
            document.Id,
            stepOrder: 3,
            agent: frontierAgent,
            prompt: frontierPrompt,
            target: ModelExecutionTarget.FrontierLlm,
            modelName: settings.FrontierModel,
            dataLeftNetwork: true,
            cancellationToken);

        document.AgentSteps.Add(frontierStep);
        document.DataLeftNetwork = true;
        document.FrontierEscalationExecuted = frontierStep.Succeeded;

        var parsed = AgentJsonParser.TryParse<FrontierEscalationOutput>(frontierRaw);
        document.FrontierAnalysisSummary = parsed is not null
            ? $"{parsed.DeepAssessment} | Action: {parsed.RecommendedAction}"
            : frontierRaw;

        if (parsed?.AdjustedRiskLevel is not null &&
            Enum.TryParse<RiskLevel>(parsed.AdjustedRiskLevel, true, out var adjustedRisk))
        {
            document.RiskLevel = adjustedRisk;
        }

        AddAuditLog(document.Id, "FrontierEscalationExecuted", "Warning",
            $"Escalated '{document.FileName}' to Frontier model '{settings.FrontierModel}' under policy '{appliedPolicy}'.",
            dataLeftNetwork: true,
            new { model = settings.FrontierModel, policy = appliedPolicy.ToString(), piiRedacted = appliedPolicy == DataEgressPolicy.RedactedFrontier });
    }

    private static async Task<(AgentStepLog Step, string RawOutput)> ExecuteAgentStepAsync(
        Guid documentId,
        int stepOrder,
        AIAgent agent,
        string prompt,
        ModelExecutionTarget target,
        string modelName,
        bool dataLeftNetwork,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var step = new AgentStepLog
        {
            InsuranceDocumentId = documentId,
            StepOrder = stepOrder,
            AgentName = agent.Name ?? $"Agent-{stepOrder}",
            ExecutionTarget = target,
            ModelName = modelName,
            DataLeftNetwork = dataLeftNetwork,
            InputPreview = prompt.Length > 500 ? prompt[..500] + "..." : prompt,
            ExecutedAtUtc = DateTimeOffset.UtcNow
        };

        try
        {
            var response = await agent.RunAsync(prompt, cancellationToken: cancellationToken);
            sw.Stop();
            var rawText = response.Text ?? string.Empty;
            step.DurationMs = sw.ElapsedMilliseconds;
            step.Succeeded = true;
            step.OutputJson = rawText;
            return (step, rawText);
        }
        catch (Exception ex)
        {
            sw.Stop();
            step.DurationMs = sw.ElapsedMilliseconds;
            step.Succeeded = false;
            step.ErrorMessage = ex.Message;
            step.OutputJson = JsonSerializer.Serialize(new { error = ex.Message });
            throw;
        }
    }

    private void AddAuditLog(Guid? docId, string eventType, string severity, string message, bool dataLeftNetwork, object metadata)
    {
        dbContext.AuditLogs.Add(new AuditLog
        {
            DocumentId = docId,
            EventType = eventType,
            Severity = severity,
            Message = message,
            DataLeftNetwork = dataLeftNetwork,
            MetadataJson = JsonSerializer.Serialize(metadata),
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
    }
}
