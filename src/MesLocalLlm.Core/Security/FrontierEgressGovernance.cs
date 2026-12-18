using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;

namespace MesLocalLlm.Core.Security;

/// <summary>
/// Allowlisted structured payload for RedactedFrontier egress (G2).
/// Contains ONLY safe structured identifiers/metrics — never raw PDF text, free notes, or person names.
/// </summary>
public sealed record AllowlistedFrontierPackage(
    Guid DocumentId,
    string ScenarioId,
    string Category,
    string? PolicyNumber,
    string? ClaimNumber,
    decimal? TotalAmountTry,
    string ComplianceStatus,
    string RiskLevel,
    int PageCount,
    int UnreadPages,
    bool PiiDetectedLocally);

public sealed record FrontierEgressPreview(
    AllowlistedFrontierPackage Package,
    string SerializedPayloadJson,
    string ContentDigest,
    string PolicyVersion,
    DataEgressPolicy EffectivePolicy,
    string? RawText = null);

public sealed record FrontierApprovalToken(
    string ContentDigest,
    string PolicyVersion,
    string ApprovedBy,
    DateTimeOffset ApprovedAtUtc);

public sealed record FrontierApprovalCheck(bool Allowed, string? DenialReason);

/// <summary>
/// Builds allowlisted structured or explicit raw-text egress previews and enforces digest + policy-version bound user approval (G2).
/// </summary>
public static class FrontierEgressGovernance
{
    private static readonly JsonSerializerOptions CanonicalJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public static string ComputePolicyVersion(SystemSettings settings) =>
        $"{settings.DefaultEgressPolicy}:{settings.FrontierModel}:{settings.UpdatedAtUtc.ToUnixTimeSeconds()}";

    /// <summary>
    /// Builds an egress preview for the effective policy (LocalOnly, RedactedFrontier, or AllowFrontier).
    /// Under RedactedFrontier, only strictly allowlisted structured fields are included and hashed.
    /// Under AllowFrontier, the raw extracted text is also included in the preview and bound into ContentDigest.
    /// </summary>
    public static FrontierEgressPreview BuildPreview(
        InsuranceDocument document,
        SystemSettings settings,
        DataEgressPolicy? requestedOverride = null)
    {
        var effectivePolicy = GovernanceRules.EffectivePolicy(settings.DefaultEgressPolicy, requestedOverride);

        // Strictly allowlisted structured fields:
        // Under RedactedFrontier, NO ExtractedText, NO Summary, NO ReviewNote, NO Findings free-text, NO person names or raw PDF.
        var package = new AllowlistedFrontierPackage(
            DocumentId: document.Id,
            ScenarioId: document.ScenarioId ?? "insurance.claim.v1",
            Category: document.Category.ToString(),
            PolicyNumber: document.PolicyNumber,
            ClaimNumber: document.ClaimNumber,
            TotalAmountTry: document.TotalAmountTry,
            ComplianceStatus: document.ComplianceStatus.ToString(),
            RiskLevel: document.RiskLevel.ToString(),
            PageCount: document.PageCount,
            UnreadPages: document.UnreadPages,
            PiiDetectedLocally: document.PiiDetected);

        var policyVersion = ComputePolicyVersion(settings);

        if (effectivePolicy == DataEgressPolicy.AllowFrontier)
        {
            var rawText = document.ExtractedText ?? string.Empty;
            var allowPayload = new
            {
                effectivePolicy = effectivePolicy.ToString(),
                package,
                rawText
            };
            var allowJson = JsonSerializer.Serialize(allowPayload, CanonicalJson);
            var allowDigest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(allowJson)));
            return new FrontierEgressPreview(package, allowJson, allowDigest, policyVersion, effectivePolicy, rawText);
        }

        var json = JsonSerializer.Serialize(package, CanonicalJson);
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));

        return new FrontierEgressPreview(package, json, digest, policyVersion, effectivePolicy, RawText: null);
    }

    public static FrontierEgressPreview BuildRedactedPreview(
        InsuranceDocument document,
        SystemSettings settings,
        DataEgressPolicy? requestedOverride = null)
    {
        var redactedOverride = requestedOverride is { } value && value < DataEgressPolicy.RedactedFrontier
            ? value
            : DataEgressPolicy.RedactedFrontier;
        return BuildPreview(document, settings, redactedOverride);
    }

    public static FrontierApprovalCheck VerifyBeforeDispatch(
        FrontierEgressPreview currentPreview,
        SystemSettings settings,
        FrontierApprovalToken? approval)
    {
        if (currentPreview.EffectivePolicy == DataEgressPolicy.LocalOnly)
        {
            return new FrontierApprovalCheck(false, "External model calls are blocked under LocalOnly policy.");
        }

        if (!settings.FrontierEnabled || string.IsNullOrWhiteSpace(settings.FrontierApiKey))
        {
            return new FrontierApprovalCheck(false, "Frontier model is disabled or API key is not configured.");
        }

        if (approval is null || string.IsNullOrWhiteSpace(approval.ApprovedBy))
        {
            return new FrontierApprovalCheck(false, "Explicit user approval bound to content digest and policy version is required before external dispatch.");
        }

        if (!string.Equals(approval.ContentDigest, currentPreview.ContentDigest, StringComparison.OrdinalIgnoreCase))
        {
            return new FrontierApprovalCheck(false, "Document content changed after approval (digest mismatch). Review the updated preview and approve again.");
        }

        if (!string.Equals(approval.PolicyVersion, currentPreview.PolicyVersion, StringComparison.Ordinal))
        {
            return new FrontierApprovalCheck(false, "Institution egress policy changed after approval. Review and approve again under the current policy.");
        }

        return new FrontierApprovalCheck(true, null);
    }
}
