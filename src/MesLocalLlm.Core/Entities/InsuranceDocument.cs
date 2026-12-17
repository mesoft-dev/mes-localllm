using MesLocalLlm.Core.Enums;

namespace MesLocalLlm.Core.Entities;

public sealed class InsuranceDocument
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = "application/pdf";
    public long FileSizeBytes { get; set; }
    public string Sha256Hash { get; set; } = string.Empty;
    public string ExtractedText { get; set; } = string.Empty;
    public int PageCount { get; set; }

    // Classification & Audit Results
    public DocumentCategory Category { get; set; } = DocumentCategory.Unknown;
    public double ClassificationConfidence { get; set; }
    public string? PolicyNumber { get; set; }
    public string? ClaimNumber { get; set; }
    public decimal? TotalAmountTry { get; set; }
    public ComplianceStatus ComplianceStatus { get; set; } = ComplianceStatus.Pending;
    public RiskLevel RiskLevel { get; set; } = RiskLevel.Low;
    public string? Summary { get; set; }
    public string FindingsJson { get; set; } = "[]";

    // Privacy & Egress Governance
    public ProcessingStatus Status { get; set; } = ProcessingStatus.Queued;
    public DataEgressPolicy AppliedEgressPolicy { get; set; } = DataEgressPolicy.LocalOnly;
    public bool DataLeftNetwork { get; set; }
    public bool PiiDetected { get; set; }
    public int PiiRedactedCount { get; set; }
    public bool FrontierEscalationRecommended { get; set; }
    public bool FrontierEscalationExecuted { get; set; }
    public ExternalCallState ExternalCallState { get; set; } = ExternalCallState.None;
    public string? ExternalCallRequestId { get; set; }
    public string? ExternalCallModel { get; set; }
    public string? ExternalCallRule { get; set; }
    public string? FrontierAnalysisSummary { get; set; }

    // Scanned pages: read by OCR, or without any text that could be read.
    public int OcrPages { get; set; }
    public int UnreadPages { get; set; }

    // The decision of the person who reviewed the document (with four-eyes dual approval for high-risk items).
    public ReviewDecision ReviewDecision { get; set; } = ReviewDecision.Pending;
    public string? ReviewedBy { get; set; }
    public DateTimeOffset? ReviewedAtUtc { get; set; }
    public string? ReviewNote { get; set; }
    public string? FirstApprovedBy { get; set; }
    public DateTimeOffset? FirstApprovedAtUtc { get; set; }
    public string? FirstApprovalNote { get; set; }

    // Team ownership & legal hold (G1 / G3).
    public string TeamId { get; set; } = "default";
    public string? UploadedBy { get; set; }
    public bool LegalHold { get; set; }
    public string? LegalHoldReason { get; set; }
    public string? LegalHoldBy { get; set; }
    public DateTimeOffset? LegalHoldAtUtc { get; set; }

    // Persisted duplicate lineage & upload idempotency (preserved even if the original is later deleted).
    public Guid? DuplicateOfId { get; set; }
    public string? DuplicateOfFileName { get; set; }
    public DateTimeOffset? DuplicateOfUploadedAtUtc { get; set; }
    public string? IdempotencyKey { get; set; }

    // Legacy compatibility mapping to the versioned scenario model (default: insurance.claim.v1).
    public string? ScenarioId { get; set; } = "insurance.claim.v1";

    public DateTimeOffset UploadedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ProcessedAtUtc { get; set; }

    public List<AgentStepLog> AgentSteps { get; set; } = [];
}

/// <summary>The uploaded PDF, kept apart from the document row so that lists never load it.</summary>
public sealed class DocumentFile
{
    public Guid DocumentId { get; set; }
    public byte[] Content { get; set; } = [];
}

public sealed class AppUser
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Username { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public UserRole Role { get; set; } = UserRole.Specialist;
    public string TeamId { get; set; } = "default";
    public bool IsActive { get; set; } = true;
    /// <summary>Kept in every session cookie; changing it signs out every session made before.</summary>
    public string SecurityStamp { get; set; } = NewSecurityStamp();
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public static string NewSecurityStamp() => Guid.NewGuid().ToString("N");
}

public sealed class AgentStepLog
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid InsuranceDocumentId { get; set; }
    public InsuranceDocument? InsuranceDocument { get; set; }

    public int StepOrder { get; set; }
    public string AgentName { get; set; } = string.Empty;
    public ModelExecutionTarget ExecutionTarget { get; set; } = ModelExecutionTarget.LocalLlm;
    public string ModelName { get; set; } = string.Empty;
    public bool DataLeftNetwork { get; set; }
    public long DurationMs { get; set; }
    /// <summary>Whether the technical LLM call completed and returned a reply.</summary>
    public bool Succeeded { get; set; } = true;
    /// <summary>Whether the model reply passed schema & domain validation.</summary>
    public bool OutputValid { get; set; } = true;
    public string? ValidationError { get; set; }
    public string? ErrorMessage { get; set; }
    public string InputPreview { get; set; } = string.Empty;
    public string OutputJson { get; set; } = string.Empty;
    public DateTimeOffset ExecutedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class AuditLog
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? DocumentId { get; set; }
    public string EventType { get; set; } = string.Empty;
    /// <summary>The signed-in user who caused the event; empty for events the system caused.</summary>
    public string? Actor { get; set; }
    public string Severity { get; set; } = "Info";
    public string Message { get; set; } = string.Empty;
    public bool DataLeftNetwork { get; set; }
    public string MetadataJson { get; set; } = "{}";
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class SystemSettings
{
    public int Id { get; set; } = 1;
    public string LocalLlmEndpoint { get; set; } = "http://localhost:11434/v1";
    public string LocalLlmModel { get; set; } = "mesguard-insurance-lora";

    public bool FrontierEnabled { get; set; } = false;
    public string FrontierEndpoint { get; set; } = "https://api.openai.com/v1";
    public string FrontierModel { get; set; } = "gpt-4o";
    public string? FrontierApiKey { get; set; }

    public DataEgressPolicy DefaultEgressPolicy { get; set; } = DataEgressPolicy.LocalOnly;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
