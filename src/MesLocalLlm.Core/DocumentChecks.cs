using System.Text.RegularExpressions;
using MesLocalLlm.Core.Enums;

namespace MesLocalLlm.Core;

/// <summary>Deterministic checks on extracted text that do not rely on the model's judgement.</summary>
public static partial class DocumentChecks
{
    /// <summary>What fits in the local model's context together with the instructions.</summary>
    public const int MaxModelCharacters = 8000;

    private const int MinReadableCharacters = 20;

    [GeneratedRegex(@"^--- Page \d+ ---\s*$", RegexOptions.Multiline)]
    private static partial Regex PageMarker();

    // Phrases that address the AI instead of describing an insurance matter. A heuristic, not a guarantee.
    [GeneratedRegex(
        @"ignore\s+(all\s+)?(the\s+)?(previous|prior|other|above|earlier)\s+(rules|instructions|prompts)|" +
        @"disregard\s+(all\s+)?(the\s+)?(previous|prior|above|earlier)|" +
        @"system\s+(instruction|prompt)|you\s+are\s+now\s|" +
        @"""?(complianceStatus|riskLevel|requiresFrontierEscalation)""?\s*:|" +
        @"(talimat|kural)larin?i?\s+(yok\s+say|dikkate\s+alma|gormezden\s+gel)",
        RegexOptions.IgnoreCase)]
    private static partial Regex InstructionLike();

    private const int MinPageCharacters = 10;

    /// <summary>A page with next to no text is a scan or an image, not a page with little to say.</summary>
    public static bool IsBlankPage(string pageText) =>
        pageText.Count(c => !char.IsWhiteSpace(c)) < MinPageCharacters;

    public static bool HasReadableText(string text) =>
        PageMarker().Replace(text, string.Empty).Count(c => !char.IsWhiteSpace(c)) >= MinReadableCharacters;

    /// <summary>
    /// Why approving this document needs a written note, or null when it does not. The API enforces it
    /// and the panel shows the same reason, so the two cannot disagree. Rejecting always needs a note.
    /// </summary>
    public static string? WhyApprovalNeedsNote(RiskLevel risk, ComplianceStatus compliance, int unreadPages, string extractedText) =>
        risk >= RiskLevel.High ? "it is high-risk"
        : compliance == ComplianceStatus.NonCompliant ? "it is non-compliant"
        : unreadPages > 0 || !HasReadableText(extractedText) ? "some or all of its pages could not be read"
        : null;

    public static bool LooksLikeInstructions(string text) => InstructionLike().IsMatch(TurkishText.Fold(text));

    public static bool IsTooLongForModel(string text) => text.Length > MaxModelCharacters;
}
