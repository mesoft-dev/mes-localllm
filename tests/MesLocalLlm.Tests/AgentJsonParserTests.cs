using MesLocalLlm.Agents.Models;
using MesLocalLlm.Core.Enums;

namespace MesLocalLlm.Tests;

public sealed class AgentJsonParserTests
{
    [Fact]
    public void TryParse_ExtractsJsonFromMarkdownCodeFence()
    {
        const string raw = """
            Here is the classification result:
            ```json
            {
              "category": "DamageAssessment",
              "confidence": 0.95,
              "policyNumber": "MSG-2026-K-884120",
              "claimNumber": "HSR-2026-004912",
              "totalAmountTry": 1620000,
              "summary": "Repair cost exceeds policy limit."
            }
            ```
            """;

        var parsed = AgentJsonParser.TryParse<ClassificationAgentOutput>(raw);

        Assert.NotNull(parsed);
        Assert.Equal("DamageAssessment", parsed!.Category);
        Assert.Equal("MSG-2026-K-884120", parsed.PolicyNumber);
        Assert.Equal(1620000m, parsed.TotalAmountTry);
    }

    [Fact]
    public void ValidateClassification_ValidResponse_Passes()
    {
        const string raw = """
            ```json
            {
              "category": "Policy",
              "confidence": 0.92,
              "policyNumber": "MSG-2026-K-884120",
              "claimNumber": null,
              "totalAmountTry": 24800,
              "summary": "Valid motor insurance policy."
            }
            ```
            """;

        var result = AgentOutputValidators.ValidateClassification(raw);

        Assert.True(result.IsValid);
        Assert.NotNull(result.Value);
        Assert.Equal(DocumentCategory.Policy, result.Value!.Category);
        Assert.Equal(0.92, result.Value.Confidence);
        Assert.Equal("MSG-2026-K-884120", result.Value.PolicyNumber);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"category": 1, "confidence": 0.9, "summary": "Numeric category."}""")]
    [InlineData("""{"category": "1", "confidence": 0.9, "summary": "Numeric string category."}""")]
    [InlineData("""{"category": "999", "confidence": 0.9, "summary": "Unknown numeric category."}""")]
    [InlineData("""{"category": "Policy", "confidence": 1.5, "summary": "Out of range high."}""")]
    [InlineData("""{"category": "Policy", "confidence": -0.1, "summary": "Out of range low."}""")]
    [InlineData("""{"category": "Policy", "summary": "Missing confidence."}""")]
    [InlineData("""{"category": "Policy", "confidence": 0.8, "summary": "   "}""")]
    public void ValidateClassification_InvalidPayloads_Fail(string raw)
    {
        var result = AgentOutputValidators.ValidateClassification(raw);

        Assert.False(result.IsValid);
        Assert.Null(result.Value);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void ValidateComplianceAudit_ValidResponse_Passes()
    {
        const string raw = """
            {
              "complianceStatus": "Compliant",
              "riskLevel": "Low",
              "findings": ["Mandatory fields present"],
              "requiresFrontierEscalation": false,
              "auditSummary": "Document meets policy requirements."
            }
            """;

        var result = AgentOutputValidators.ValidateComplianceAudit(raw);

        Assert.True(result.IsValid);
        Assert.NotNull(result.Value);
        Assert.Equal(ComplianceStatus.Compliant, result.Value!.ComplianceStatus);
        Assert.Equal(RiskLevel.Low, result.Value.RiskLevel);
        Assert.Single(result.Value.Findings);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"complianceStatus": "Compliant", "findings": [], "auditSummary": "Missing risk level."}""")]
    [InlineData("""{"complianceStatus": "Pending", "riskLevel": "Low", "findings": [], "auditSummary": "Pending is not a finished audit."}""")]
    [InlineData("""{"complianceStatus": "Compliant", "riskLevel": "999", "findings": [], "auditSummary": "Numeric risk level."}""")]
    [InlineData("""{"complianceStatus": "1", "riskLevel": "Low", "findings": [], "auditSummary": "Numeric compliance status."}""")]
    [InlineData("""{"complianceStatus": "Compliant", "riskLevel": 2, "findings": [], "auditSummary": "JSON number risk level."}""")]
    [InlineData("""{"complianceStatus": "Compliant", "riskLevel": "Low", "findings": "not-an-array", "auditSummary": "Bad findings."}""")]
    public void ValidateComplianceAudit_InvalidPayloads_Fail(string raw)
    {
        var result = AgentOutputValidators.ValidateComplianceAudit(raw);

        Assert.False(result.IsValid);
        Assert.Null(result.Value);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void ValidateFrontierEscalation_ValidResponse_Passes()
    {
        const string raw = """
            {
              "deepAssessment": "Multi-clause water damage overlap confirmed.",
              "recommendedAction": "Escalate to legal subrogation team.",
              "adjustedRiskLevel": "High"
            }
            """;

        var result = AgentOutputValidators.ValidateFrontierEscalation(raw);

        Assert.True(result.IsValid);
        Assert.Equal(RiskLevel.High, result.Value!.AdjustedRiskLevel);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"deepAssessment": "Review", "recommendedAction": "Check", "adjustedRiskLevel": "999"}""")]
    [InlineData("""{"deepAssessment": "Review", "recommendedAction": "Check", "adjustedRiskLevel": 0}""")]
    [InlineData("""{"deepAssessment": "", "recommendedAction": "Check", "adjustedRiskLevel": "Low"}""")]
    public void ValidateFrontierEscalation_InvalidPayloads_Fail(string raw)
    {
        var result = AgentOutputValidators.ValidateFrontierEscalation(raw);

        Assert.False(result.IsValid);
        Assert.Null(result.Value);
        Assert.NotEmpty(result.Errors);
    }
}
