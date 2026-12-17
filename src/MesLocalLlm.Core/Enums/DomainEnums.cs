namespace MesLocalLlm.Core.Enums;

public enum DocumentCategory
{
    Unknown = 0,
    Policy = 1,
    ClaimReport = 2,
    DamageAssessment = 3,
    RepairInvoice = 4,
    HealthPreAuth = 5,
    DisputeAppeal = 6
}

public enum ComplianceStatus
{
    Pending = 0,
    Compliant = 1,
    NeedsReview = 2,
    NonCompliant = 3
}

public enum RiskLevel
{
    Low = 0,
    Medium = 1,
    High = 2,
    Critical = 3
}

/// <summary>A person's decision on a processed document.</summary>
public enum ReviewDecision
{
    Pending = 0,
    Approved = 1,
    Rejected = 2
}

public enum ProcessingStatus
{
    Queued = 0,
    Processing = 1,
    Completed = 2,
    Failed = 3
}

/// <summary>
/// Controls whether document data is strictly kept on-premise (zero data egress)
/// or allowed to escalate to a Frontier LLM via API key.
/// </summary>
public enum DataEgressPolicy
{
    /// <summary>100% local processing. Never sends any payload outside the local network.</summary>
    LocalOnly = 0,

    /// <summary>Allows Frontier escalation ONLY after PII (TCKN, IBAN, phone, email) is redacted.</summary>
    RedactedFrontier = 1,

    /// <summary>Allows full document escalation to Frontier LLM when explicitly requested.</summary>
    AllowFrontier = 2
}

public enum ModelExecutionTarget
{
    LocalLlm = 0,
    FrontierLlm = 1
}

/// <summary>Personal account role for separation of duties (G1).</summary>
public enum UserRole
{
    Specialist = 0,
    Admin = 1,
    Auditor = 2
}

public enum JobStatus
{
    Queued = 0,
    Claimed = 1,
    Completed = 2,
    Failed = 3
}

/// <summary>Explicit auditable lifecycle of an optional external Frontier LLM call (G4).</summary>
public enum ExternalCallState
{
    None = 0,
    BlockedByPolicy = 1,
    DispatchedUncertain = 2,
    Succeeded = 3,
    Failed = 4
}
