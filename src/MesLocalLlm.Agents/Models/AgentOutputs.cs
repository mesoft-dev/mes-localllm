using System.Text.Json;
using System.Text.RegularExpressions;

namespace MesLocalLlm.Agents.Models;

public sealed record ClassificationAgentOutput(
    string Category,
    double Confidence,
    string? PolicyNumber,
    string? ClaimNumber,
    decimal? TotalAmountTry,
    string Summary);

public sealed record ComplianceAuditAgentOutput(
    string ComplianceStatus,
    string RiskLevel,
    List<string> Findings,
    bool RequiresFrontierEscalation,
    string AuditSummary);

public sealed record FrontierEscalationOutput(
    string DeepAssessment,
    string RecommendedAction,
    string? AdjustedRiskLevel);

public static partial class AgentJsonParser
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    [GeneratedRegex(@"```(?:json)?\s*([\s\S]*?)\s*```", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex MarkdownFenceRegex();

    public static T? TryParse<T>(string rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return default;
        }

        var candidate = rawText.Trim();
        var fenceMatch = MarkdownFenceRegex().Match(candidate);
        if (fenceMatch.Success)
        {
            candidate = fenceMatch.Groups[1].Value.Trim();
        }

        var firstBrace = candidate.IndexOf('{');
        var lastBrace = candidate.LastIndexOf('}');
        if (firstBrace >= 0 && lastBrace > firstBrace)
        {
            candidate = candidate[firstBrace..(lastBrace + 1)];
        }

        try
        {
            return JsonSerializer.Deserialize<T>(candidate, JsonOptions);
        }
        catch (JsonException)
        {
            return default;
        }
    }
}
