using MesLocalLlm.Core.Enums;

namespace MesLocalLlm.Core.Entities;

public enum RuleOutcome
{
    NotEvaluated = 0,
    Pass = 1,
    Mismatch = 2,
    Unknown = 3
}

/// <summary>
/// A sector-agnostic review case. Holds one or more documents assigned to scenario-defined roles,
/// separating technical processing status, deterministic rule evaluation verdict, and human decision.
/// </summary>
public sealed class ReviewCase
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = string.Empty;
    public string ScenarioId { get; set; } = string.Empty;
    public string ScenarioVersion { get; set; } = "v1";

    // Strictly separated states (Ü1):
    public ProcessingStatus ProcessingStatus { get; set; } = ProcessingStatus.Queued;
    public RuleOutcome EvaluationOutcome { get; set; } = RuleOutcome.NotEvaluated;
    public ReviewDecision ReviewDecision { get; set; } = ReviewDecision.Pending;

    public string? ProcessingError { get; set; }
    public DataEgressPolicy AppliedEgressPolicy { get; set; } = DataEgressPolicy.LocalOnly;
    public bool DataLeftNetwork { get; set; }

    public string TeamId { get; set; } = "default";
    public string? CreatedBy { get; set; }
    public string? FirstApprovedBy { get; set; }
    public DateTimeOffset? FirstApprovedAtUtc { get; set; }
    public string? FirstApprovalNote { get; set; }
    public string? ReviewedBy { get; set; }
    public DateTimeOffset? ReviewedAtUtc { get; set; }
    public string? ReviewNote { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? AnalyzedAtUtc { get; set; }

    public List<CaseDocument> Documents { get; set; } = [];
    public List<CaseFieldEvidence> FieldEvidences { get; set; } = [];
    public List<CaseRuleResult> RuleResults { get; set; } = [];
    public List<CaseFieldRevision> FieldRevisions { get; set; } = [];
}

/// <summary>
/// Links an uploaded document to a ReviewCase under a scenario-defined role (e.g. policy, invoice, inspection_report).
/// </summary>
public sealed class CaseDocument
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CaseId { get; set; }
    public ReviewCase? Case { get; set; }

    public Guid DocumentId { get; set; }
    public InsuranceDocument? Document { get; set; }

    public string Role { get; set; } = string.Empty;
    public int DisplayOrder { get; set; }
    public DateTimeOffset AttachedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Extracted (or human-corrected) field value with full source traceability:
/// document, page number, optional repeating row index/key, raw text, normalized value, unit/currency, quote and OCR flag.
/// </summary>
public sealed class CaseFieldEvidence
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CaseId { get; set; }
    public ReviewCase? Case { get; set; }

    public Guid DocumentId { get; set; }
    public string Role { get; set; } = string.Empty;
    public string FieldKey { get; set; } = string.Empty;
    public int? RowIndex { get; set; }
    public string? RowKey { get; set; }

    public string? RawValue { get; set; }
    public string? NormalizedText { get; set; }
    public decimal? NormalizedNumber { get; set; }
    public string? Unit { get; set; }
    public string? Currency { get; set; }

    public int PageNumber { get; set; } = 1;
    public string? Quote { get; set; }
    public bool FromOcr { get; set; }

    public bool IsOverridden { get; set; }
    public string? OriginalRawValue { get; set; }
    public string? OverriddenBy { get; set; }
    public DateTimeOffset? OverriddenAtUtc { get; set; }
    public string? OverrideReason { get; set; }
}

/// <summary>
/// Deterministic rule evaluation result linked back to source field evidences.
/// </summary>
public sealed class CaseRuleResult
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CaseId { get; set; }
    public ReviewCase? Case { get; set; }

    public string RuleId { get; set; } = string.Empty;
    public string RuleTitle { get; set; } = string.Empty;
    public string ScenarioVersion { get; set; } = "v1";
    public int? RowIndex { get; set; }
    public string? GroupKey { get; set; }

    public RuleOutcome Outcome { get; set; } = RuleOutcome.Unknown;
    public string Message { get; set; } = string.Empty;
    public string? ExpectedValue { get; set; }
    public string? ActualValue { get; set; }
    public decimal? Difference { get; set; }
    public string? Unit { get; set; }

    /// <summary>JSON array of CaseFieldEvidence Guid values supporting this finding.</summary>
    public string EvidenceIdsJson { get; set; } = "[]";
    public DateTimeOffset EvaluatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Immutable revision history when an expert corrects an extracted field value.
/// </summary>
public sealed class CaseFieldRevision
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CaseId { get; set; }
    public ReviewCase? Case { get; set; }

    public Guid FieldEvidenceId { get; set; }
    public string FieldKey { get; set; } = string.Empty;
    public int? RowIndex { get; set; }
    public string? OldRawValue { get; set; }
    public string? NewRawValue { get; set; }
    public string? OldUnit { get; set; }
    public string? NewUnit { get; set; }
    public string? OldCurrency { get; set; }
    public string? NewCurrency { get; set; }

    public string Actor { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string ScenarioVersion { get; set; } = "v1";
    public DateTimeOffset RevisedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
