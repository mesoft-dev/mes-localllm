using MesLocalLlm.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace MesLocalLlm.Infrastructure.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<InsuranceDocument> Documents => Set<InsuranceDocument>();
    public DbSet<AgentStepLog> AgentSteps => Set<AgentStepLog>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<SystemSettings> Settings => Set<SystemSettings>();
    public DbSet<DocumentFile> DocumentFiles => Set<DocumentFile>();
    public DbSet<AppUser> Users => Set<AppUser>();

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
            entity.Property(x => x.ReviewDecision).HasConversion<string>().HasMaxLength(20);
            entity.Property(x => x.ReviewedBy).HasMaxLength(64);
            entity.Property(x => x.ReviewNote).HasMaxLength(1000);
            entity.Property(x => x.DuplicateOfFileName).HasMaxLength(260);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(128);

            entity.HasIndex(x => x.UploadedAtUtc);
            entity.HasIndex(x => x.Category);
            entity.HasIndex(x => x.ComplianceStatus);
            entity.HasIndex(x => x.PolicyNumber);
            entity.HasIndex(x => x.Sha256Hash);
            entity.HasIndex(x => x.IdempotencyKey)
                .IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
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
    }
}
