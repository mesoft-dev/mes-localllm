using System.Text.Json.Serialization;
using MesLocalLlm.Core.Enums;

namespace MesLocalLlm.Core.DTOs;

public sealed record DashboardSummaryDto(
    int TotalDocuments,
    int LocalOnlyDocuments,
    int FrontierEscalatedDocuments,
    int CompliantDocuments,
    int FlaggedDocuments,
    int PendingReviewDocuments,
    double ZeroEgressPercentage,
    Dictionary<string, int> CategoryBreakdown);

public sealed record DocumentListItemDto(
    Guid Id,
    string FileName,
    string Category,
    double ClassificationConfidence,
    string? PolicyNumber,
    string? ClaimNumber,
    decimal? TotalAmountTry,
    string ComplianceStatus,
    string RiskLevel,
    string Status,
    bool DataLeftNetwork,
    bool PiiDetected,
    bool FrontierEscalationRecommended,
    bool FrontierEscalationExecuted,
    DateTimeOffset UploadedAtUtc,
    DateTimeOffset? ProcessedAtUtc,
    bool IsDuplicate,
    string ReviewDecision,
    string ExternalCallState = "None");

public sealed record DocumentListPageDto(IReadOnlyList<DocumentListItemDto> Items, int Total);

public sealed record DocumentDetailDto(
    Guid Id,
    string FileName,
    long FileSizeBytes,
    int PageCount,
    string Category,
    double ClassificationConfidence,
    string? PolicyNumber,
    string? ClaimNumber,
    decimal? TotalAmountTry,
    string ComplianceStatus,
    string RiskLevel,
    string Status,
    string? Summary,
    IReadOnlyList<string> Findings,
    string AppliedEgressPolicy,
    bool DataLeftNetwork,
    bool PiiDetected,
    int PiiRedactedCount,
    bool FrontierEscalationRecommended,
    bool FrontierEscalationExecuted,
    string? FrontierAnalysisSummary,
    string ExtractedTextPreview,
    DateTimeOffset UploadedAtUtc,
    DateTimeOffset? ProcessedAtUtc,
    IReadOnlyList<AgentStepLogDto> AgentSteps,
    string ReviewDecision,
    string? ReviewedBy,
    DateTimeOffset? ReviewedAtUtc,
    string? ReviewNote,
    int OcrPages,
    int UnreadPages,
    bool HasOriginalFile,
    // Why approving needs a note (the API's own rule), or null when it does not.
    string? ApprovalNoteReason,
    bool IsDuplicate = false,
    Guid? DuplicateOfId = null,
    string? DuplicateOfFileName = null,
    DateTimeOffset? DuplicateOfUploadedAtUtc = null,
    string ExternalCallState = "None",
    string? ExternalCallRequestId = null);

public sealed record ReviewRequest(string Decision, string? Note);

public sealed record DeleteDocumentRequest(string? Reason);

public sealed record AgentStepLogDto(
    Guid Id,
    int StepOrder,
    string AgentName,
    string ExecutionTarget,
    string ModelName,
    bool DataLeftNetwork,
    long DurationMs,
    bool Succeeded,
    string? ErrorMessage,
    string OutputJson,
    DateTimeOffset ExecutedAtUtc,
    bool OutputValid = true,
    string? ValidationError = null);

public sealed record AuditLogDto(
    Guid Id,
    Guid? DocumentId,
    string EventType,
    string Severity,
    string? Actor,
    string Message,
    bool DataLeftNetwork,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MetadataJson,
    DateTimeOffset CreatedAtUtc);

public sealed record Credentials(string Username, string Password);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed record SystemSettingsDto(
    string LocalLlmEndpoint,
    string LocalLlmModel,
    bool FrontierEnabled,
    string FrontierEndpoint,
    string FrontierModel,
    bool HasFrontierApiKey,
    string? FrontierApiKeyMasked,
    DataEgressPolicy DefaultEgressPolicy,
    DateTimeOffset UpdatedAtUtc);

public sealed record UpdateSystemSettingsRequest(
    string LocalLlmEndpoint,
    string LocalLlmModel,
    bool FrontierEnabled,
    string FrontierEndpoint,
    string FrontierModel,
    string? FrontierApiKey,
    DataEgressPolicy DefaultEgressPolicy);
