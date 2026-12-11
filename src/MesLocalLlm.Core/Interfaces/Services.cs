using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;

namespace MesLocalLlm.Core.Interfaces;

public sealed record PdfExtractionResult(string Text, int PageCount);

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

public interface IInsuranceAgentWorkflow
{
    Task<InsuranceDocument> ProcessDocumentAsync(
        InsuranceDocument document,
        bool requestFrontierEscalation,
        DataEgressPolicy? overridePolicy,
        CancellationToken cancellationToken = default);
}

public interface ISettingsService
{
    Task<SystemSettings> GetSettingsAsync(CancellationToken cancellationToken = default);
    Task<SystemSettings> UpdateSettingsAsync(SystemSettings updated, CancellationToken cancellationToken = default);
}
