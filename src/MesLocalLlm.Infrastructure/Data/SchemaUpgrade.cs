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
        """ALTER TABLE app_users ADD COLUMN IF NOT EXISTS "SecurityStamp" varchar(64) NOT NULL DEFAULT md5(random()::text)"""
    ];

    public static async Task ApplyAsync(AppDbContext db, CancellationToken cancellationToken = default)
    {
        foreach (var statement in Statements)
        {
            await db.Database.ExecuteSqlRawAsync(statement, cancellationToken);
        }
    }
}
