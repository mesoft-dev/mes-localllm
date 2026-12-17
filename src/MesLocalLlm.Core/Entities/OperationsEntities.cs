using MesLocalLlm.Core.Enums;

namespace MesLocalLlm.Core.Entities;

/// <summary>
/// Institution-configurable retention schedule per data artifact class (G3).
/// </summary>
public sealed class RetentionPolicy
{
    public int Id { get; set; } = 1;
    public int PdfRetentionDays { get; set; } = 365;
    public int ExtractedTextRetentionDays { get; set; } = 365;
    public int AgentOutputRetentionDays { get; set; } = 180;
    public int AuditLogRetentionDays { get; set; } = 2555;
    public int BackupRetentionDays { get; set; } = 90;
    public string? UpdatedBy { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Permanent tombstone written whenever a document or PDF is purged/deleted (G3).
/// Replayed after a backup restore drill so deleted customer data cannot resurrect.
/// </summary>
public sealed class DeletionTombstone
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DocumentId { get; set; }
    public string Sha256Hash { get; set; } = string.Empty;
    public string Scope { get; set; } = "Document"; // Document | PdfOnly
    public string Actor { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public DateTimeOffset DeletedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Persistent processing job with lease ownership, bounded retries, stage tracking,
/// and G4 guard preventing automatic retry of uncertain external Frontier calls (T1).
/// </summary>
public sealed class DocumentProcessingJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DocumentId { get; set; }
    public bool RequestFrontierEscalation { get; set; }
    public DataEgressPolicy? OverridePolicy { get; set; }

    public JobStatus Status { get; set; } = JobStatus.Queued;
    public string Stage { get; set; } = "Queued";
    public string? WorkerId { get; set; }
    public DateTimeOffset? LeaseExpiresAtUtc { get; set; }
    public int AttemptCount { get; set; }
    public int MaxAttempts { get; set; } = 3;
    public bool FrontierCallDispatched { get; set; }
    public string? LastError { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAtUtc { get; set; }
}
