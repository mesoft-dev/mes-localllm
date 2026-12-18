using MesLocalLlm.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace MesLocalLlm.Infrastructure.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<InsuranceDocument> Documents => Set<InsuranceDocument>();
    public DbSet<AgentStepLog> AgentSteps => Set<AgentStepLog>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<SystemSettings> Settings => Set<SystemSettings>();
    public DbSet<DocumentFile> DocumentFiles => Set<DocumentFile>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<ReviewCase> Cases => Set<ReviewCase>();
    public DbSet<CaseDocument> CaseDocuments => Set<CaseDocument>();
    public DbSet<CaseFieldEvidence> CaseFieldEvidences => Set<CaseFieldEvidence>();
    public DbSet<CaseRuleResult> CaseRuleResults => Set<CaseRuleResult>();
    public DbSet<CaseFieldRevision> CaseFieldRevisions => Set<CaseFieldRevision>();
    public DbSet<RetentionPolicy> RetentionPolicies => Set<RetentionPolicy>();
    public DbSet<DeletionTombstone> DeletionTombstones => Set<DeletionTombstone>();
    public DbSet<DocumentProcessingJob> ProcessingJobs => Set<DocumentProcessingJob>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<InsuranceDocument>(entity =>
        {
            entity.ToTable("insurance_documents");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.FileName).HasMaxLength(260).IsRequired();
            entity.Property(x => x.ContentType).HasMaxLength(120);
            entity.Property(x => x.Sha256Hash).HasMaxLength(64);
            entity.Property(x => x.PolicyNumber).HasMaxLength(64);
            entity.Property(x => x.ClaimNumber).HasMaxLength(64);
            entity.Property(x => x.TotalAmountTry).HasPrecision(18, 2);
            entity.Property(x => x.Category).HasConversion<string>().HasMaxLength(40);
            entity.Property(x => x.ComplianceStatus).HasConversion<string>().HasMaxLength(30);
            entity.Property(x => x.RiskLevel).HasConversion<string>().HasMaxLength(20);
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(x => x.AppliedEgressPolicy).HasConversion<string>().HasMaxLength(30);
            entity.Property(x => x.ExternalCallState).HasConversion<string>().HasMaxLength(30);
            entity.Property(x => x.ExternalCallRequestId).HasMaxLength(64);
            entity.Property(x => x.ExternalCallModel).HasMaxLength(120);
            entity.Property(x => x.ExternalCallRule).HasMaxLength(120);
            entity.Property(x => x.ReviewDecision).HasConversion<string>().HasMaxLength(20);
            entity.Property(x => x.ReviewedBy).HasMaxLength(64);
            entity.Property(x => x.ReviewNote).HasMaxLength(1000);
            entity.Property(x => x.FirstApprovedBy).HasMaxLength(64);
            entity.Property(x => x.FirstApprovalNote).HasMaxLength(1000);
            entity.Property(x => x.TeamId).HasMaxLength(64).IsRequired();
            entity.Property(x => x.UploadedBy).HasMaxLength(64);
            entity.Property(x => x.LegalHoldReason).HasMaxLength(500);
            entity.Property(x => x.LegalHoldBy).HasMaxLength(64);
            entity.Property(x => x.DuplicateOfFileName).HasMaxLength(260);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(128);
            entity.Property(x => x.ScenarioId).HasMaxLength(100);

            entity.HasIndex(x => x.UploadedAtUtc);
            entity.HasIndex(x => x.Category);
            entity.HasIndex(x => x.ComplianceStatus);
            entity.HasIndex(x => x.PolicyNumber);
            entity.HasIndex(x => x.Sha256Hash);
            entity.HasIndex(x => new { x.TeamId, x.IdempotencyKey })
                .IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(x => new { x.TeamId, x.Category })
                .HasDatabaseName("ix_insurance_documents_team_category");
            entity.HasIndex(x => new { x.TeamId, x.DataLeftNetwork, x.ComplianceStatus, x.Status, x.ReviewDecision })
                .HasDatabaseName("ix_insurance_documents_team_dashboard");
            entity.HasIndex(x => new { x.Status, x.ReviewDecision })
                .HasDatabaseName("ix_insurance_documents_status_review");
        });

        modelBuilder.Entity<DocumentFile>(entity =>
        {
            entity.ToTable("document_files");
            entity.HasKey(x => x.DocumentId);
            entity.HasOne<InsuranceDocument>()
                .WithOne()
                .HasForeignKey<DocumentFile>(x => x.DocumentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AppUser>(entity =>
        {
            entity.ToTable("app_users");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Username).HasMaxLength(64).IsRequired();
            entity.Property(x => x.PasswordHash).HasMaxLength(300).IsRequired();
            entity.Property(x => x.Role).HasConversion<string>().HasMaxLength(30);
            entity.Property(x => x.TeamId).HasMaxLength(64).IsRequired();
            entity.Property(x => x.SecurityStamp).HasMaxLength(64).IsRequired();
        });

        modelBuilder.Entity<AgentStepLog>(entity =>
        {
            entity.ToTable("agent_step_logs");
            entity.HasKey(x => x.Id);
            // Ids are assigned in code; without this EF treats new steps added via
            // document.AgentSteps as existing rows and issues UPDATE instead of INSERT.
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.AgentName).HasMaxLength(100).IsRequired();
            entity.Property(x => x.ModelName).HasMaxLength(120).IsRequired();
            entity.Property(x => x.ExecutionTarget).HasConversion<string>().HasMaxLength(30);
            entity.Property(x => x.ValidationError).HasMaxLength(1000);

            entity.HasOne(x => x.InsuranceDocument)
                .WithMany(d => d.AgentSteps)
                .HasForeignKey(x => x.InsuranceDocumentId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(x => new { x.InsuranceDocumentId, x.StepOrder });
        });

        modelBuilder.Entity<AuditLog>(entity =>
        {
            entity.ToTable("audit_logs");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.EventType).HasMaxLength(80).IsRequired();
            entity.Property(x => x.Actor).HasMaxLength(64);
            entity.Property(x => x.Severity).HasMaxLength(20).IsRequired();
            entity.Property(x => x.Message).HasMaxLength(1000).IsRequired();
            entity.HasIndex(x => x.CreatedAtUtc);
            entity.HasIndex(x => x.DocumentId);
        });

        modelBuilder.Entity<SystemSettings>(entity =>
        {
            entity.ToTable("system_settings");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.LocalLlmEndpoint).HasMaxLength(300).IsRequired();
            entity.Property(x => x.LocalLlmModel).HasMaxLength(120).IsRequired();
            entity.Property(x => x.FrontierEndpoint).HasMaxLength(300).IsRequired();
            entity.Property(x => x.FrontierModel).HasMaxLength(120).IsRequired();
            entity.Property(x => x.FrontierApiKey).HasMaxLength(500);
            entity.Property(x => x.DefaultEgressPolicy).HasConversion<string>().HasMaxLength(30);
        });

        modelBuilder.Entity<ReviewCase>(entity =>
        {
            entity.ToTable("review_cases");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Title).HasMaxLength(260).IsRequired();
            entity.Property(x => x.ScenarioId).HasMaxLength(100).IsRequired();
            entity.Property(x => x.ScenarioVersion).HasMaxLength(32).IsRequired();
            entity.Property(x => x.ProcessingStatus).HasConversion<string>().HasMaxLength(20);
            entity.Property(x => x.EvaluationOutcome).HasConversion<string>().HasMaxLength(20);
            entity.Property(x => x.ReviewDecision).HasConversion<string>().HasMaxLength(20);
            entity.Property(x => x.AppliedEgressPolicy).HasConversion<string>().HasMaxLength(30);
            entity.Property(x => x.ProcessingError).HasMaxLength(1000);
            entity.Property(x => x.TeamId).HasMaxLength(64).IsRequired();
            entity.Property(x => x.CreatedBy).HasMaxLength(64);
            entity.Property(x => x.FirstApprovedBy).HasMaxLength(64);
            entity.Property(x => x.FirstApprovalNote).HasMaxLength(1000);
            entity.Property(x => x.ReviewedBy).HasMaxLength(64);
            entity.Property(x => x.ReviewNote).HasMaxLength(1000);

            entity.HasIndex(x => x.CreatedAtUtc);
            entity.HasIndex(x => x.ScenarioId);
        });

        modelBuilder.Entity<CaseDocument>(entity =>
        {
            entity.ToTable("case_documents");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.Role).HasMaxLength(80).IsRequired();

            entity.HasOne(x => x.Case)
                .WithMany(c => c.Documents)
                .HasForeignKey(x => x.CaseId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(x => x.Document)
                .WithMany()
                .HasForeignKey(x => x.DocumentId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(x => new { x.CaseId, x.Role });
        });

        modelBuilder.Entity<CaseFieldEvidence>(entity =>
        {
            entity.ToTable("case_field_evidences");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.Role).HasMaxLength(80).IsRequired();
            entity.Property(x => x.FieldKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.RowKey).HasMaxLength(160);
            entity.Property(x => x.RawValue).HasMaxLength(500);
            entity.Property(x => x.NormalizedText).HasMaxLength(500);
            entity.Property(x => x.NormalizedNumber).HasPrecision(18, 6);
            entity.Property(x => x.Unit).HasMaxLength(40);
            entity.Property(x => x.Currency).HasMaxLength(16);
            entity.Property(x => x.Quote).HasMaxLength(600);
            entity.Property(x => x.OriginalRawValue).HasMaxLength(500);
            entity.Property(x => x.OverriddenBy).HasMaxLength(64);
            entity.Property(x => x.OverrideReason).HasMaxLength(500);

            entity.HasOne(x => x.Case)
                .WithMany(c => c.FieldEvidences)
                .HasForeignKey(x => x.CaseId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(x => new { x.CaseId, x.FieldKey });
        });

        modelBuilder.Entity<CaseRuleResult>(entity =>
        {
            entity.ToTable("case_rule_results");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.RuleId).HasMaxLength(100).IsRequired();
            entity.Property(x => x.RuleTitle).HasMaxLength(200).IsRequired();
            entity.Property(x => x.ScenarioVersion).HasMaxLength(32).IsRequired();
            entity.Property(x => x.GroupKey).HasMaxLength(200);
            entity.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(20);
            entity.Property(x => x.Message).HasMaxLength(1000).IsRequired();
            entity.Property(x => x.ExpectedValue).HasMaxLength(200);
            entity.Property(x => x.ActualValue).HasMaxLength(200);
            entity.Property(x => x.Difference).HasPrecision(18, 6);
            entity.Property(x => x.Unit).HasMaxLength(40);

            entity.HasOne(x => x.Case)
                .WithMany(c => c.RuleResults)
                .HasForeignKey(x => x.CaseId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(x => new { x.CaseId, x.RuleId });
        });

        modelBuilder.Entity<CaseFieldRevision>(entity =>
        {
            entity.ToTable("case_field_revisions");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.FieldKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.OldRawValue).HasMaxLength(500);
            entity.Property(x => x.NewRawValue).HasMaxLength(500);
            entity.Property(x => x.OldUnit).HasMaxLength(40);
            entity.Property(x => x.NewUnit).HasMaxLength(40);
            entity.Property(x => x.OldCurrency).HasMaxLength(16);
            entity.Property(x => x.NewCurrency).HasMaxLength(16);
            entity.Property(x => x.Actor).HasMaxLength(64).IsRequired();
            entity.Property(x => x.Reason).HasMaxLength(500).IsRequired();
            entity.Property(x => x.ScenarioVersion).HasMaxLength(32).IsRequired();

            entity.HasOne(x => x.Case)
                .WithMany(c => c.FieldRevisions)
                .HasForeignKey(x => x.CaseId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(x => new { x.CaseId, x.RevisedAtUtc });
        });

        modelBuilder.Entity<RetentionPolicy>(entity =>
        {
            entity.ToTable("retention_policies");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.UpdatedBy).HasMaxLength(64);
        });

        modelBuilder.Entity<DeletionTombstone>(entity =>
        {
            entity.ToTable("deletion_tombstones");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Sha256Hash).HasMaxLength(64).IsRequired();
            entity.Property(x => x.Scope).HasMaxLength(30).IsRequired();
            entity.Property(x => x.Actor).HasMaxLength(64).IsRequired();
            entity.Property(x => x.Reason).HasMaxLength(500);
            entity.HasIndex(x => x.DocumentId);
        });

        modelBuilder.Entity<DocumentProcessingJob>(entity =>
        {
            entity.ToTable("document_processing_jobs");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(x => x.OverridePolicy).HasConversion<string>().HasMaxLength(30);
            entity.Property(x => x.Stage).HasMaxLength(60).IsRequired();
            entity.Property(x => x.WorkerId).HasMaxLength(100);
            entity.Property(x => x.LastError).HasMaxLength(1000);
            entity.HasIndex(x => new { x.Status, x.LeaseExpiresAtUtc });
            entity.HasIndex(x => x.DocumentId);
        });

        // SQLite (tests only) cannot ORDER BY or compare DateTimeOffset. Store UTC ticks: full precision,
        // and every stored value is UTC. (DateTimeOffsetToBinaryConverter loses sub-millisecond precision.)
        if (string.Equals(Database.ProviderName, "Microsoft.EntityFrameworkCore.Sqlite", StringComparison.Ordinal))
        {
            var utcDateTimeOffsetConverter = new ValueConverter<DateTimeOffset, long>(
                v => v.UtcTicks,
                v => new DateTimeOffset(v, TimeSpan.Zero));
            var nullableUtcDateTimeOffsetConverter = new ValueConverter<DateTimeOffset?, long?>(
                v => v.HasValue ? v.Value.UtcTicks : null,
                v => v.HasValue ? new DateTimeOffset(v.Value, TimeSpan.Zero) : null);

            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                foreach (var property in entityType.GetProperties())
                {
                    if (property.ClrType == typeof(DateTimeOffset))
                    {
                        property.SetValueConverter(utcDateTimeOffsetConverter);
                    }
                    else if (property.ClrType == typeof(DateTimeOffset?))
                    {
                        property.SetValueConverter(nullableUtcDateTimeOffsetConverter);
                    }
                }
            }
        }
    }
}
