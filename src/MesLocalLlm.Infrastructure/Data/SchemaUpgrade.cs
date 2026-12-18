using Microsoft.EntityFrameworkCore;

namespace MesLocalLlm.Infrastructure.Data;

/// <summary>
/// EnsureCreated only builds a database that has no tables yet. A database made by an earlier version
/// keeps its old tables, so this adds what later versions need. Every statement can run again safely.
/// </summary>
public static class SchemaUpgrade
{
    private static readonly string[] Statements =
    [
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "ReviewDecision" varchar(20) NOT NULL DEFAULT 'Pending'""",
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "ReviewedBy" varchar(64) NULL""",
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "ReviewedAtUtc" timestamp with time zone NULL""",
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "ReviewNote" varchar(1000) NULL""",
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "OcrPages" integer NOT NULL DEFAULT 0""",
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "UnreadPages" integer NOT NULL DEFAULT 0""",
        """ALTER TABLE audit_logs ADD COLUMN IF NOT EXISTS "Actor" varchar(64) NULL""",
        """
        CREATE TABLE IF NOT EXISTS document_files (
            "DocumentId" uuid PRIMARY KEY REFERENCES insurance_documents ("Id") ON DELETE CASCADE,
            "Content" bytea NOT NULL)
        """,
        """
        CREATE TABLE IF NOT EXISTS app_users (
            "Id" uuid PRIMARY KEY,
            "Username" varchar(64) NOT NULL,
            "PasswordHash" varchar(300) NOT NULL,
            "CreatedAtUtc" timestamp with time zone NOT NULL)
        """,
        // Accounts made before this column get one random stamp; their old cookies have none, so they sign in once more.
        """ALTER TABLE app_users ADD COLUMN IF NOT EXISTS "SecurityStamp" varchar(64) NOT NULL DEFAULT md5(random()::text)""",
        // H2: Track whether a technically successful model response passed output validation.
        """ALTER TABLE agent_step_logs ADD COLUMN IF NOT EXISTS "OutputValid" boolean NOT NULL DEFAULT TRUE""",
        """ALTER TABLE agent_step_logs ADD COLUMN IF NOT EXISTS "ValidationError" varchar(1000) NULL""",
        // H4: Persist duplicate lineage (preserved even if original is deleted) and upload idempotency key.
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "DuplicateOfId" uuid NULL""",
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "DuplicateOfFileName" varchar(260) NULL""",
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "DuplicateOfUploadedAtUtc" timestamp with time zone NULL""",
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "IdempotencyKey" varchar(128) NULL""",
        """CREATE INDEX IF NOT EXISTS ix_insurance_documents_sha256_hash ON insurance_documents ("Sha256Hash")""",
        // Ü1: Legacy compatibility scenario mapping + sector-agnostic review cases, evidences, rules, revisions.
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "ScenarioId" varchar(100) NULL DEFAULT 'insurance.claim.v1'""",
        """
        CREATE TABLE IF NOT EXISTS review_cases (
            "Id" uuid PRIMARY KEY,
            "Title" varchar(260) NOT NULL,
            "ScenarioId" varchar(100) NOT NULL,
            "ScenarioVersion" varchar(32) NOT NULL,
            "ProcessingStatus" varchar(20) NOT NULL DEFAULT 'Queued',
            "EvaluationOutcome" varchar(20) NOT NULL DEFAULT 'NotEvaluated',
            "ReviewDecision" varchar(20) NOT NULL DEFAULT 'Pending',
            "ProcessingError" varchar(1000) NULL,
            "AppliedEgressPolicy" varchar(30) NOT NULL DEFAULT 'LocalOnly',
            "DataLeftNetwork" boolean NOT NULL DEFAULT FALSE,
            "CreatedBy" varchar(64) NULL,
            "ReviewedBy" varchar(64) NULL,
            "ReviewedAtUtc" timestamp with time zone NULL,
            "ReviewNote" varchar(1000) NULL,
            "CreatedAtUtc" timestamp with time zone NOT NULL,
            "AnalyzedAtUtc" timestamp with time zone NULL)
        """,
        """CREATE INDEX IF NOT EXISTS ix_review_cases_created_at ON review_cases ("CreatedAtUtc")""",
        """CREATE INDEX IF NOT EXISTS ix_review_cases_scenario_id ON review_cases ("ScenarioId")""",
        """
        CREATE TABLE IF NOT EXISTS case_documents (
            "Id" uuid PRIMARY KEY,
            "CaseId" uuid NOT NULL REFERENCES review_cases ("Id") ON DELETE CASCADE,
            "DocumentId" uuid NOT NULL REFERENCES insurance_documents ("Id") ON DELETE CASCADE,
            "Role" varchar(80) NOT NULL,
            "DisplayOrder" integer NOT NULL DEFAULT 0,
            "AttachedAtUtc" timestamp with time zone NOT NULL)
        """,
        """CREATE INDEX IF NOT EXISTS ix_case_documents_case_role ON case_documents ("CaseId", "Role")""",
        """
        CREATE TABLE IF NOT EXISTS case_field_evidences (
            "Id" uuid PRIMARY KEY,
            "CaseId" uuid NOT NULL REFERENCES review_cases ("Id") ON DELETE CASCADE,
            "DocumentId" uuid NOT NULL,
            "Role" varchar(80) NOT NULL,
            "FieldKey" varchar(100) NOT NULL,
            "RowIndex" integer NULL,
            "RowKey" varchar(160) NULL,
            "RawValue" varchar(500) NULL,
            "NormalizedText" varchar(500) NULL,
            "NormalizedNumber" numeric(18,6) NULL,
            "Unit" varchar(40) NULL,
            "Currency" varchar(16) NULL,
            "PageNumber" integer NOT NULL DEFAULT 1,
            "Quote" varchar(600) NULL,
            "FromOcr" boolean NOT NULL DEFAULT FALSE,
            "IsOverridden" boolean NOT NULL DEFAULT FALSE,
            "OriginalRawValue" varchar(500) NULL,
            "OverriddenBy" varchar(64) NULL,
            "OverriddenAtUtc" timestamp with time zone NULL,
            "OverrideReason" varchar(500) NULL)
        """,
        """CREATE INDEX IF NOT EXISTS ix_case_field_evidences_case_field ON case_field_evidences ("CaseId", "FieldKey")""",
        """
        CREATE TABLE IF NOT EXISTS case_rule_results (
            "Id" uuid PRIMARY KEY,
            "CaseId" uuid NOT NULL REFERENCES review_cases ("Id") ON DELETE CASCADE,
            "RuleId" varchar(100) NOT NULL,
            "RuleTitle" varchar(200) NOT NULL,
            "ScenarioVersion" varchar(32) NOT NULL,
            "RowIndex" integer NULL,
            "GroupKey" varchar(200) NULL,
            "Outcome" varchar(20) NOT NULL,
            "Message" varchar(1000) NOT NULL,
            "ExpectedValue" varchar(200) NULL,
            "ActualValue" varchar(200) NULL,
            "Difference" numeric(18,6) NULL,
            "Unit" varchar(40) NULL,
            "EvidenceIdsJson" text NOT NULL DEFAULT '[]',
            "EvaluatedAtUtc" timestamp with time zone NOT NULL)
        """,
        """CREATE INDEX IF NOT EXISTS ix_case_rule_results_case_rule ON case_rule_results ("CaseId", "RuleId")""",
        """
        CREATE TABLE IF NOT EXISTS case_field_revisions (
            "Id" uuid PRIMARY KEY,
            "CaseId" uuid NOT NULL REFERENCES review_cases ("Id") ON DELETE CASCADE,
            "FieldEvidenceId" uuid NOT NULL,
            "FieldKey" varchar(100) NOT NULL,
            "RowIndex" integer NULL,
            "OldRawValue" varchar(500) NULL,
            "NewRawValue" varchar(500) NULL,
            "OldUnit" varchar(40) NULL,
            "NewUnit" varchar(40) NULL,
            "OldCurrency" varchar(16) NULL,
            "NewCurrency" varchar(16) NULL,
            "Actor" varchar(64) NOT NULL,
            "Reason" varchar(500) NOT NULL,
            "ScenarioVersion" varchar(32) NOT NULL,
            "RevisedAtUtc" timestamp with time zone NOT NULL)
        """,
        """CREATE INDEX IF NOT EXISTS ix_case_field_revisions_case_time ON case_field_revisions ("CaseId", "RevisedAtUtc")""",
        // G1: Personal accounts (role + team), team-scoped files, and four-eyes dual approval columns.
        """ALTER TABLE app_users ADD COLUMN IF NOT EXISTS "Role" varchar(30) NOT NULL DEFAULT 'Admin'""",
        """ALTER TABLE app_users ADD COLUMN IF NOT EXISTS "TeamId" varchar(64) NOT NULL DEFAULT 'default'""",
        """ALTER TABLE app_users ADD COLUMN IF NOT EXISTS "IsActive" boolean NOT NULL DEFAULT TRUE""",
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "TeamId" varchar(64) NOT NULL DEFAULT 'default'""",
        """DROP INDEX IF EXISTS ux_insurance_documents_idempotency_key""",
        "DROP INDEX IF EXISTS \"IX_insurance_documents_IdempotencyKey\"",
        """CREATE UNIQUE INDEX IF NOT EXISTS ux_insurance_documents_team_idempotency_key ON insurance_documents ("TeamId", "IdempotencyKey") WHERE "IdempotencyKey" IS NOT NULL""",
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "UploadedBy" varchar(64) NULL""",
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "FirstApprovedBy" varchar(64) NULL""",
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "FirstApprovedAtUtc" timestamp with time zone NULL""",
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "FirstApprovalNote" varchar(1000) NULL""",
        """ALTER TABLE review_cases ADD COLUMN IF NOT EXISTS "TeamId" varchar(64) NOT NULL DEFAULT 'default'""",
        """ALTER TABLE review_cases ADD COLUMN IF NOT EXISTS "FirstApprovedBy" varchar(64) NULL""",
        """ALTER TABLE review_cases ADD COLUMN IF NOT EXISTS "FirstApprovedAtUtc" timestamp with time zone NULL""",
        """ALTER TABLE review_cases ADD COLUMN IF NOT EXISTS "FirstApprovalNote" varchar(1000) NULL""",
        // G3: Legal hold, retention schedules, and deletion tombstones.
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "LegalHold" boolean NOT NULL DEFAULT FALSE""",
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "LegalHoldReason" varchar(500) NULL""",
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "LegalHoldBy" varchar(64) NULL""",
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "LegalHoldAtUtc" timestamp with time zone NULL""",
        """
        CREATE TABLE IF NOT EXISTS retention_policies (
            "Id" integer PRIMARY KEY,
            "PdfRetentionDays" integer NOT NULL DEFAULT 365,
            "ExtractedTextRetentionDays" integer NOT NULL DEFAULT 365,
            "AgentOutputRetentionDays" integer NOT NULL DEFAULT 180,
            "AuditLogRetentionDays" integer NOT NULL DEFAULT 2555,
            "BackupRetentionDays" integer NOT NULL DEFAULT 90,
            "UpdatedBy" varchar(64) NULL,
            "UpdatedAtUtc" timestamp with time zone NOT NULL)
        """,
        """
        CREATE TABLE IF NOT EXISTS deletion_tombstones (
            "Id" uuid PRIMARY KEY,
            "DocumentId" uuid NOT NULL,
            "Sha256Hash" varchar(64) NOT NULL,
            "Scope" varchar(30) NOT NULL,
            "Actor" varchar(64) NOT NULL,
            "Reason" varchar(500) NULL,
            "DeletedAtUtc" timestamp with time zone NOT NULL)
        """,
        """CREATE INDEX IF NOT EXISTS ix_deletion_tombstones_doc ON deletion_tombstones ("DocumentId")""",
        // T1: Persistent document processing job queue.
        """
        CREATE TABLE IF NOT EXISTS document_processing_jobs (
            "Id" uuid PRIMARY KEY,
            "DocumentId" uuid NOT NULL,
            "RequestFrontierEscalation" boolean NOT NULL DEFAULT FALSE,
            "OverridePolicy" varchar(30) NULL,
            "Status" varchar(20) NOT NULL DEFAULT 'Queued',
            "Stage" varchar(60) NOT NULL DEFAULT 'Queued',
            "WorkerId" varchar(100) NULL,
            "LeaseExpiresAtUtc" timestamp with time zone NULL,
            "AttemptCount" integer NOT NULL DEFAULT 0,
            "MaxAttempts" integer NOT NULL DEFAULT 3,
            "FrontierCallDispatched" boolean NOT NULL DEFAULT FALSE,
            "LastError" varchar(1000) NULL,
            "CreatedAtUtc" timestamp with time zone NOT NULL,
            "CompletedAtUtc" timestamp with time zone NULL)
        """,
        """CREATE INDEX IF NOT EXISTS ix_jobs_status_lease ON document_processing_jobs ("Status", "LeaseExpiresAtUtc")""",
        """CREATE INDEX IF NOT EXISTS ix_jobs_doc ON document_processing_jobs ("DocumentId")""",
        // G4: Explicit auditable external model call states and request tracking.
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "ExternalCallState" varchar(30) NOT NULL DEFAULT 'None'""",
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "ExternalCallRequestId" varchar(64) NULL""",
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "ExternalCallModel" varchar(120) NULL""",
        """ALTER TABLE insurance_documents ADD COLUMN IF NOT EXISTS "ExternalCallRule" varchar(120) NULL""",
        // Dashboard aggregation & awaiting-review composite indexes.
        """CREATE INDEX IF NOT EXISTS ix_insurance_documents_team_category ON insurance_documents ("TeamId", "Category")""",
        """CREATE INDEX IF NOT EXISTS ix_insurance_documents_team_dashboard ON insurance_documents ("TeamId", "DataLeftNetwork", "ComplianceStatus", "Status", "ReviewDecision")""",
        """CREATE INDEX IF NOT EXISTS ix_insurance_documents_status_review ON insurance_documents ("Status", "ReviewDecision")"""
    ];

    public static async Task ApplyAsync(AppDbContext db, CancellationToken cancellationToken = default)
    {
        if (!db.Database.IsNpgsql())
        {
            return;
        }

        foreach (var statement in Statements)
        {
            await db.Database.ExecuteSqlRawAsync(statement, cancellationToken);
        }
    }
}
