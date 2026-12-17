using System.Text.Json;
using System.Text.RegularExpressions;
using MesLocalLlm.Core.Enums;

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

public sealed record ValidatedClassification(
    DocumentCategory Category,
    double Confidence,
    string? PolicyNumber,
    string? ClaimNumber,
    decimal? TotalAmountTry,
    string Summary);

public sealed record ValidatedComplianceAudit(
    ComplianceStatus ComplianceStatus,
    RiskLevel RiskLevel,
    IReadOnlyList<string> Findings,
    bool RequiresFrontierEscalation,
    string AuditSummary);

public sealed record ValidatedFrontierEscalation(
    string DeepAssessment,
    string RecommendedAction,
    RiskLevel? AdjustedRiskLevel);

public sealed record AgentValidationResult<T>(
    bool IsValid,
    T? Value,
    IReadOnlyList<string> Errors)
{
    public string? ErrorSummary => Errors.Count == 0 ? null : string.Join("; ", Errors);

    public static AgentValidationResult<T> Ok(T value) => new(true, value, []);
    public static AgentValidationResult<T> Fail(params string[] errors) => new(false, default, errors);
    public static AgentValidationResult<T> Fail(IReadOnlyList<string> errors) => new(false, default, errors);
}

public static partial class AgentJsonParser
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    [GeneratedRegex(@"```(?:json)?\s*([\s\S]*?)\s*```", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex MarkdownFenceRegex();

    public static string? ExtractJsonObject(string rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return null;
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

        return candidate;
    }

    public static T? TryParse<T>(string rawText)
    {
        var candidate = ExtractJsonObject(rawText);
        if (candidate is null)
        {
            return default;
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

/// <summary>
/// Dedicated schema &amp; domain validators for each agent response.
/// Rejects empty objects, missing required fields, numeric enum values (e.g. "999" or 1),
/// out-of-range confidence scores, and non-terminal statuses like "Pending".
/// </summary>
public static class AgentOutputValidators
{
    public static AgentValidationResult<ValidatedClassification> ValidateClassification(string rawText)
    {
        if (!TryParseObject(rawText, out var doc, out var parseError))
        {
            return AgentValidationResult<ValidatedClassification>.Fail(parseError!);
        }

        using (doc)
        {
            var root = doc.RootElement;
            var errors = new List<string>();

            DocumentCategory category = DocumentCategory.Unknown;
            if (!TryGetPropertyIgnoreCase(root, "category", out var categoryEl))
            {
                errors.Add("Missing required field 'category'.");
            }
            else if (!TryParseNamedEnum(categoryEl, out category))
            {
                errors.Add("Field 'category' must be a valid named DocumentCategory string.");
            }

            double confidence = 0;
            if (!TryGetPropertyIgnoreCase(root, "confidence", out var confidenceEl))
            {
                errors.Add("Missing required field 'confidence'.");
            }
            else if (confidenceEl.ValueKind != JsonValueKind.Number ||
                     !confidenceEl.TryGetDouble(out confidence) ||
                     !double.IsFinite(confidence) ||
                     confidence < 0.0 ||
                     confidence > 1.0)
            {
                errors.Add("Field 'confidence' must be a finite number between 0 and 1.");
            }

            string summary = string.Empty;
            if (!TryGetPropertyIgnoreCase(root, "summary", out var summaryEl) ||
                summaryEl.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(summaryEl.GetString()))
            {
                errors.Add("Missing or empty required field 'summary'.");
            }
            else
            {
                summary = summaryEl.GetString()!.Trim();
            }

            string? policyNumber = ReadOptionalString(root, "policyNumber", errors);
            string? claimNumber = ReadOptionalString(root, "claimNumber", errors);
            decimal? totalAmountTry = ReadOptionalNonNegativeDecimal(root, "totalAmountTry", errors);

            if (errors.Count > 0)
            {
                return AgentValidationResult<ValidatedClassification>.Fail(errors);
            }

            return AgentValidationResult<ValidatedClassification>.Ok(new ValidatedClassification(
                category,
                confidence,
                policyNumber,
                claimNumber,
                totalAmountTry,
                summary));
        }
    }

    public static AgentValidationResult<ValidatedComplianceAudit> ValidateComplianceAudit(string rawText)
    {
        if (!TryParseObject(rawText, out var doc, out var parseError))
        {
            return AgentValidationResult<ValidatedComplianceAudit>.Fail(parseError!);
        }

        using (doc)
        {
            var root = doc.RootElement;
            var errors = new List<string>();

            ComplianceStatus complianceStatus = ComplianceStatus.NeedsReview;
            if (!TryGetPropertyIgnoreCase(root, "complianceStatus", out var statusEl))
            {
                errors.Add("Missing required field 'complianceStatus'.");
            }
            else if (!TryParseNamedEnum(statusEl, out complianceStatus))
            {
                errors.Add("Field 'complianceStatus' must be one of: Compliant, NeedsReview, NonCompliant.");
            }
            else if (complianceStatus == ComplianceStatus.Pending)
            {
                errors.Add("Field 'complianceStatus' cannot be 'Pending' for a completed audit.");
            }

            RiskLevel riskLevel = RiskLevel.Medium;
            if (!TryGetPropertyIgnoreCase(root, "riskLevel", out var riskEl))
            {
                errors.Add("Missing required field 'riskLevel'.");
            }
            else if (!TryParseNamedEnum(riskEl, out riskLevel))
            {
                errors.Add("Field 'riskLevel' must be one of: Low, Medium, High, Critical.");
            }

            var findings = new List<string>();
            if (!TryGetPropertyIgnoreCase(root, "findings", out var findingsEl))
            {
                errors.Add("Missing required field 'findings'.");
            }
            else if (findingsEl.ValueKind != JsonValueKind.Array)
            {
                errors.Add("Field 'findings' must be a JSON array of strings.");
            }
            else
            {
                foreach (var item in findingsEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String)
                    {
                        errors.Add("Every entry in 'findings' must be a string.");
                        break;
                    }

                    var text = item.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        findings.Add(text);
                    }
                }
            }

            bool requiresFrontier = false;
            if (TryGetPropertyIgnoreCase(root, "requiresFrontierEscalation", out var frontierEl))
            {
                if (frontierEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    requiresFrontier = frontierEl.GetBoolean();
                }
                else
                {
                    errors.Add("Field 'requiresFrontierEscalation' must be a boolean.");
                }
            }

            string auditSummary = string.Empty;
            if (!TryGetPropertyIgnoreCase(root, "auditSummary", out var summaryEl) ||
                summaryEl.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(summaryEl.GetString()))
            {
                errors.Add("Missing or empty required field 'auditSummary'.");
            }
            else
            {
                auditSummary = summaryEl.GetString()!.Trim();
            }

            if (errors.Count > 0)
            {
                return AgentValidationResult<ValidatedComplianceAudit>.Fail(errors);
            }

            return AgentValidationResult<ValidatedComplianceAudit>.Ok(new ValidatedComplianceAudit(
                complianceStatus,
                riskLevel,
                findings,
                requiresFrontier,
                auditSummary));
        }
    }

    public static AgentValidationResult<ValidatedFrontierEscalation> ValidateFrontierEscalation(string rawText)
    {
        if (!TryParseObject(rawText, out var doc, out var parseError))
        {
            return AgentValidationResult<ValidatedFrontierEscalation>.Fail(parseError!);
        }

        using (doc)
        {
            var root = doc.RootElement;
            var errors = new List<string>();

            string deepAssessment = string.Empty;
            if (!TryGetPropertyIgnoreCase(root, "deepAssessment", out var assessmentEl) ||
                assessmentEl.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(assessmentEl.GetString()))
            {
                errors.Add("Missing or empty required field 'deepAssessment'.");
            }
            else
            {
                deepAssessment = assessmentEl.GetString()!.Trim();
            }

            string recommendedAction = string.Empty;
            if (!TryGetPropertyIgnoreCase(root, "recommendedAction", out var actionEl) ||
                actionEl.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(actionEl.GetString()))
            {
                errors.Add("Missing or empty required field 'recommendedAction'.");
            }
            else
            {
                recommendedAction = actionEl.GetString()!.Trim();
            }

            RiskLevel? adjustedRiskLevel = null;
            if (TryGetPropertyIgnoreCase(root, "adjustedRiskLevel", out var riskEl) &&
                riskEl.ValueKind != JsonValueKind.Null)
            {
                if (riskEl.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(riskEl.GetString()))
                {
                    adjustedRiskLevel = null;
                }
                else if (TryParseNamedEnum(riskEl, out RiskLevel parsedRisk))
                {
                    adjustedRiskLevel = parsedRisk;
                }
                else
                {
                    errors.Add("Field 'adjustedRiskLevel' must be null or one of: Low, Medium, High, Critical.");
                }
            }

            if (errors.Count > 0)
            {
                return AgentValidationResult<ValidatedFrontierEscalation>.Fail(errors);
            }

            return AgentValidationResult<ValidatedFrontierEscalation>.Ok(new ValidatedFrontierEscalation(
                deepAssessment,
                recommendedAction,
                adjustedRiskLevel));
        }
    }

    private static bool TryParseObject(string rawText, out JsonDocument doc, out string? error)
    {
        doc = null!;
        var candidate = AgentJsonParser.ExtractJsonObject(rawText);
        if (candidate is null)
        {
            error = "Model response did not contain a JSON object.";
            return false;
        }

        try
        {
            var parsed = JsonDocument.Parse(candidate);
            if (parsed.RootElement.ValueKind != JsonValueKind.Object)
            {
                parsed.Dispose();
                error = "Model response JSON root must be an object.";
                return false;
            }

            doc = parsed;
            error = null;
            return true;
        }
        catch (JsonException)
        {
            error = "Model response contained malformed JSON.";
            return false;
        }
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    /// <summary>
    /// Accepts ONLY declared enum member names as JSON strings.
    /// Rejects JSON numbers (e.g. 1) and numeric strings (e.g. "999", "0", "-1").
    /// </summary>
    private static bool TryParseNamedEnum<TEnum>(JsonElement element, out TEnum parsed)
        where TEnum : struct, Enum
    {
        parsed = default;
        if (element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var raw = element.GetString()?.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var matchedName = Enum.GetNames<TEnum>()
            .FirstOrDefault(n => string.Equals(n, raw, StringComparison.OrdinalIgnoreCase));
        if (matchedName is null)
        {
            return false;
        }

        return Enum.TryParse(matchedName, ignoreCase: false, out parsed) && Enum.IsDefined(parsed);
    }

    private static string? ReadOptionalString(JsonElement root, string name, List<string> errors)
    {
        if (!TryGetPropertyIgnoreCase(root, name, out var el) || el.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (el.ValueKind != JsonValueKind.String)
        {
            errors.Add($"Field '{name}' must be a string or null.");
            return null;
        }

        var text = el.GetString()?.Trim();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static decimal? ReadOptionalNonNegativeDecimal(JsonElement root, string name, List<string> errors)
    {
        if (!TryGetPropertyIgnoreCase(root, name, out var el) || el.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (el.ValueKind != JsonValueKind.Number || !el.TryGetDecimal(out var value) || value < 0)
        {
            errors.Add($"Field '{name}' must be a non-negative number or null.");
            return null;
        }

        return value;
    }
}
