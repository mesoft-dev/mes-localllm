using MesLocalLlm.Core.Entities;

namespace MesLocalLlm.Core.DTOs;

public sealed record ScenarioSummaryDto(
    string Id,
    string Version,
    string Name,
    string Description,
    string MaxEgressPolicy,
    IReadOnlyList<ScenarioRoleDto> Roles,
    IReadOnlyList<ScenarioFieldDto> Fields,
    IReadOnlyList<ScenarioRuleSummaryDto> Rules);

public sealed record ScenarioRoleDto(
    string Id,
    string Label,
    int MinCount,
    int MaxCount,
    bool RepeatingRows);

public sealed record ScenarioFieldDto(
    string Key,
    string Label,
    string Role,
    string DataType,
    bool Repeating,
    bool Required,
    bool ShowInTable);

public sealed record ScenarioRuleSummaryDto(
    string Id,
    string Title,
    string Operation);

public sealed record CreateCaseRequest(
    string ScenarioId,
    string? ScenarioVersion,
    string? Title);

public sealed record CaseListItemDto(
    Guid Id,
    string Title,
    string ScenarioId,
    string ScenarioVersion,
    string ProcessingStatus,
    string EvaluationOutcome,
    string ReviewDecision,
    int DocumentCount,
    int MismatchCount,
    int UnknownCount,
    bool DataLeftNetwork,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? AnalyzedAtUtc);

public sealed record CaseDocumentDto(
    Guid Id,
    Guid DocumentId,
    string Role,
    string FileName,
    int PageCount,
    int OcrPages,
    int UnreadPages,
    bool HasOriginalFile,
    DateTimeOffset AttachedAtUtc);

public sealed record CaseFieldEvidenceDto(
    Guid Id,
    Guid DocumentId,
    string Role,
    string FieldKey,
    int? RowIndex,
    string? RowKey,
    string? RawValue,
    string? NormalizedText,
    decimal? NormalizedNumber,
    string? Unit,
    string? Currency,
    int PageNumber,
    string? Quote,
    bool FromOcr,
    bool IsOverridden,
    string? OriginalRawValue,
    string? OverriddenBy,
    DateTimeOffset? OverriddenAtUtc,
    string? OverrideReason);

public sealed record CaseRuleResultDto(
    Guid Id,
    string RuleId,
    string RuleTitle,
    string ScenarioVersion,
    int? RowIndex,
    string? GroupKey,
    string Outcome,
    string Message,
    string? ExpectedValue,
    string? ActualValue,
    decimal? Difference,
    string? Unit,
    IReadOnlyList<Guid> EvidenceIds,
    DateTimeOffset EvaluatedAtUtc);

public sealed record CaseFieldRevisionDto(
    Guid Id,
    Guid FieldEvidenceId,
    string FieldKey,
    int? RowIndex,
    string? OldRawValue,
    string? NewRawValue,
    string Actor,
    string Reason,
    string ScenarioVersion,
    DateTimeOffset RevisedAtUtc);

public sealed record CaseDetailDto(
    Guid Id,
    string Title,
    string ScenarioId,
    string ScenarioVersion,
    string ProcessingStatus,
    string EvaluationOutcome,
    string ReviewDecision,
    string? ProcessingError,
    string AppliedEgressPolicy,
    bool DataLeftNetwork,
    string? CreatedBy,
    string? ReviewedBy,
    DateTimeOffset? ReviewedAtUtc,
    string? ReviewNote,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? AnalyzedAtUtc,
    IReadOnlyList<CaseDocumentDto> Documents,
    IReadOnlyList<CaseFieldEvidenceDto> FieldEvidences,
    IReadOnlyList<CaseRuleResultDto> RuleResults,
    IReadOnlyList<CaseFieldRevisionDto> FieldRevisions);

public sealed record UpdateFieldEvidenceRequest(
    string? RawValue,
    string? Unit,
    string? Currency,
    string Reason);

public sealed record CaseReviewRequest(
    string Decision,
    string? Note);
