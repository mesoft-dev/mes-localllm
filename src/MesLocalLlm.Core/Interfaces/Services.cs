using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Security;

namespace MesLocalLlm.Core.Interfaces;

/// <param name="PageTexts">The text of each page, when the extractor reports pages separately.</param>
/// <param name="PageHasImages">Whether each page draws an image, when the extractor reports it. A page
/// with no text and no image is blank on purpose, not a scan.</param>
public sealed record PdfExtractionResult(
    string Text,
    int PageCount,
    IReadOnlyList<string>? PageTexts = null,
    IReadOnlyList<bool>? PageHasImages = null)
{
    /// <summary>Page numbers (from 1) that look like scans: next to no text, and an image unless that is unknown.</summary>
    public IReadOnlyList<int> ScannedPages() =>
        PageTexts is null
            ? []
            : Enumerable.Range(1, PageTexts.Count)
                .Where(p => DocumentChecks.IsBlankPage(PageTexts[p - 1]) &&
                            (PageHasImages is null || p > PageHasImages.Count || PageHasImages[p - 1]))
                .ToList();

    /// <summary>Joins page texts the way the extractor does, with a marker before every page but the first.</summary>
    public static string JoinPages(IReadOnlyList<string> pages) =>
        string.Join(Environment.NewLine, pages.Select((text, i) =>
            i == 0 ? text : $"{Environment.NewLine}--- Page {i + 1} ---{Environment.NewLine}{text}")).Trim();
}

/// <summary>Reads text from page images, for scanned pages that have no text of their own.</summary>
public interface IOcrService
{
    /// <summary>False when the language data is missing or the native libraries cannot load.</summary>
    bool IsAvailable { get; }

    /// <summary>Reads the given pages (numbered from 1). Pages that cannot be read are left out.</summary>
    Task<IReadOnlyDictionary<int, string>> RecognizeAsync(byte[] pdf, IReadOnlyList<int> pageNumbers, CancellationToken cancellationToken);
}

public interface IPdfTextExtractor
{
    PdfExtractionResult Extract(Stream pdfStream);
}

public sealed record PiiRedactionResult(string RedactedText, int RedactedCount, IReadOnlyList<string> DetectedTypes);

public interface IPiiRedactor
{
    PiiRedactionResult Redact(string text);
}

public sealed record DocumentAnalysisRequest(
    Guid DocumentId,
    string FileName,
    string ExtractedText,
    DataEgressPolicy EgressPolicy,
    bool RequestFrontierEscalation);

public sealed record FrontierEscalationResult(
    bool Approved,
    string? DenialReason,
    FrontierEgressPreview Preview,
    InsuranceDocument Document);

public interface IInsuranceAgentWorkflow
{
    Task<InsuranceDocument> ProcessDocumentAsync(
        InsuranceDocument document,
        bool requestFrontierEscalation,
        DataEgressPolicy? overridePolicy,
        CancellationToken cancellationToken = default);

    Task<FrontierEscalationResult> ExecuteApprovedFrontierEscalationAsync(
        InsuranceDocument document,
        FrontierApprovalToken approval,
        DataEgressPolicy? overridePolicy = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Sector-agnostic multi-document workflow driven by versioned declarative scenarios (Ü2/Ü3).
/// </summary>
public interface IDocumentWorkflow
{
    Task<ReviewCase> AnalyzeCaseAsync(
        Guid caseId,
        string? actor = null,
        CancellationToken cancellationToken = default);

    Task<ReviewCase> CorrectFieldAndReevaluateAsync(
        Guid caseId,
        Guid evidenceId,
        string? newRawValue,
        string? newUnit,
        string? newCurrency,
        string actor,
        string reason,
        CancellationToken cancellationToken = default);
}

public interface ISettingsService
{
    Task<SystemSettings> GetSettingsAsync(CancellationToken cancellationToken = default);
    Task<SystemSettings> UpdateSettingsAsync(SystemSettings updated, CancellationToken cancellationToken = default);
}
