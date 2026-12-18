using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace MesLocalLlm.Tests;

/// <summary>
/// H3 acceptance tests: document deletion and its audit log commit in a single transaction,
/// rollback preserves document + PDF + steps on audit failure, and duplicate deletes emit at most one event.
/// </summary>
public sealed class DocumentDeletionServiceTests
{
    [Fact]
    public async Task DeleteAsync_WhenAuditWriteFails_RollsBackDocumentPdfAndAgentSteps()
    {
        using var fixture = new TestDatabase();
        var docId = await SeedDocumentWithPdfAndStepsAsync(fixture, "secret-policy-text-12345");

        await using (var db = fixture.CreateContext(new FailAuditLogSaveInterceptor()))
        {
            var service = new DocumentDeletionService(db);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.DeleteAsync(docId, "admin", "Cleanup test", "127.0.0.1"));
        }

        await using var verifyDb = fixture.CreateContext();
        Assert.NotNull(await verifyDb.Documents.FindAsync(docId));
        Assert.NotNull(await verifyDb.DocumentFiles.FindAsync(docId));
        Assert.Equal(2, await verifyDb.AgentSteps.CountAsync(s => s.InsuranceDocumentId == docId));
        Assert.Equal(0, await verifyDb.AuditLogs.CountAsync(a => a.EventType == "DocumentDeleted"));
    }

    [Fact]
    public async Task DeleteAsync_OnSuccess_RemovesDocumentPdfSteps_AndWritesSinglePermanentAuditWithoutContent()
    {
        using var fixture = new TestDatabase();
        const string sensitiveBody = "SENSITIVE_TCKN_98765432109_PRIVATE_CONTENT";
        var docId = await SeedDocumentWithPdfAndStepsAsync(fixture, sensitiveBody);

        await using (var db = fixture.CreateContext())
        {
            var service = new DocumentDeletionService(db);
            var outcome = await service.DeleteAsync(docId, "alice", "Uploaded wrong PDF", "10.0.0.5");
            Assert.Equal(DocumentDeleteOutcome.Deleted, outcome);
        }

        await using var verifyDb = fixture.CreateContext();
        Assert.Null(await verifyDb.Documents.FindAsync(docId));
        Assert.Null(await verifyDb.DocumentFiles.FindAsync(docId));
        Assert.Equal(0, await verifyDb.AgentSteps.CountAsync(s => s.InsuranceDocumentId == docId));

        var logs = await verifyDb.AuditLogs.Where(a => a.EventType == "DocumentDeleted").ToListAsync();
        var log = Assert.Single(logs);
        Assert.Equal(docId, log.DocumentId);
        Assert.Equal("alice", log.Actor);
        Assert.Contains("Uploaded wrong PDF", log.Message);
        Assert.Contains("Uploaded wrong PDF", log.MetadataJson);
        Assert.DoesNotContain(sensitiveBody, log.Message);
        Assert.DoesNotContain(sensitiveBody, log.MetadataJson);
    }

    [Fact]
    public async Task DeleteAsync_CalledTwiceForSameDocument_ProducesSingleAuditEvent()
    {
        using var fixture = new TestDatabase();
        var docId = await SeedDocumentWithPdfAndStepsAsync(fixture, "Policy text");

        await using (var db1 = fixture.CreateContext())
        await using (var db2 = fixture.CreateContext())
        {
            var svc1 = new DocumentDeletionService(db1);
            var svc2 = new DocumentDeletionService(db2);

            var first = await svc1.DeleteAsync(docId, "alice", "Duplicate cleanup", "127.0.0.1");
            var second = await svc2.DeleteAsync(docId, "bob", "Retry cleanup", "127.0.0.1");

            Assert.Equal(DocumentDeleteOutcome.Deleted, first);
            Assert.Equal(DocumentDeleteOutcome.NotFound, second);
        }

        await using var verifyDb = fixture.CreateContext();
        var logs = await verifyDb.AuditLogs.Where(a => a.EventType == "DocumentDeleted").ToListAsync();
        Assert.Single(logs);
    }

    [Fact]
    public async Task DeleteAsync_WhileProcessing_ReturnsInProgressAndWritesNoAuditEvent()
    {
        using var fixture = new TestDatabase();
        var docId = await SeedDocumentWithPdfAndStepsAsync(fixture, "Policy text", ProcessingStatus.Processing);

        await using (var db = fixture.CreateContext())
        {
            var service = new DocumentDeletionService(db);
            var outcome = await service.DeleteAsync(docId, "alice", "Too early", "127.0.0.1");
            Assert.Equal(DocumentDeleteOutcome.InProgress, outcome);
        }

        await using var verifyDb = fixture.CreateContext();
        Assert.NotNull(await verifyDb.Documents.FindAsync(docId));
        Assert.Equal(0, await verifyDb.AuditLogs.CountAsync(a => a.EventType == "DocumentDeleted"));
    }

    [Fact]
    public async Task DeleteAsync_WhenUnderLegalHold_ReturnsLegalHoldAndPreservesDocumentPdfStepsAndAudit()
    {
        using var fixture = new TestDatabase();
        var docId = await SeedDocumentWithPdfAndStepsAsync(fixture, "Held policy text", legalHold: true);

        await using (var db = fixture.CreateContext())
        {
            var service = new DocumentDeletionService(db);
            var outcome = await service.DeleteAsync(docId, "admin", "test", "127.0.0.1");
            Assert.Equal(DocumentDeleteOutcome.LegalHold, outcome);
        }

        await using var verifyDb = fixture.CreateContext();
        Assert.NotNull(await verifyDb.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == docId));
        Assert.NotNull(await verifyDb.DocumentFiles.AsNoTracking().FirstOrDefaultAsync(f => f.DocumentId == docId));
        Assert.Equal(2, await verifyDb.AgentSteps.CountAsync(s => s.InsuranceDocumentId == docId));
        Assert.Equal(0, await verifyDb.AuditLogs.CountAsync(a => a.EventType == "DocumentDeleted"));
        Assert.Equal(0, await verifyDb.DeletionTombstones.CountAsync(t => t.DocumentId == docId));
    }

    [Fact]
    public async Task DeleteAsync_WhenLegalHoldEnabledConcurrentlyBeforeDelete_AtomicallyReturnsLegalHold()
    {
        using var fixture = new TestDatabase();
        var docId = await SeedDocumentWithPdfAndStepsAsync(fixture, "Race policy text", legalHold: false);

        var interceptor = new ConcurrentLegalHoldBeforeDeleteInterceptor(docId);
        await using (var db = fixture.CreateContext(interceptor))
        {
            var service = new DocumentDeletionService(db);
            var outcome = await service.DeleteAsync(docId, "admin", "race test", "127.0.0.1");
            Assert.Equal(DocumentDeleteOutcome.LegalHold, outcome);
        }

        Assert.True(interceptor.Injected);
        await using var verifyDb = fixture.CreateContext();
        var remaining = await verifyDb.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == docId);
        Assert.NotNull(remaining);
        Assert.NotNull(await verifyDb.DocumentFiles.AsNoTracking().FirstOrDefaultAsync(f => f.DocumentId == docId));
        Assert.Equal(2, await verifyDb.AgentSteps.CountAsync(s => s.InsuranceDocumentId == docId));
        Assert.Equal(0, await verifyDb.AuditLogs.CountAsync(a => a.EventType == "DocumentDeleted"));
        Assert.Equal(0, await verifyDb.DeletionTombstones.CountAsync(t => t.DocumentId == docId));
    }

    private static async Task<Guid> SeedDocumentWithPdfAndStepsAsync(
        TestDatabase fixture,
        string extractedText,
        ProcessingStatus status = ProcessingStatus.Completed,
        bool legalHold = false)
    {
        await using var db = fixture.CreateContext();
        var doc = new InsuranceDocument
        {
            FileName = "sample_policy.pdf",
            Sha256Hash = "abc123",
            ExtractedText = extractedText,
            Status = status,
            LegalHold = legalHold,
            LegalHoldReason = legalHold ? "Litigation hold" : null,
            AgentSteps =
            [
                new AgentStepLog { StepOrder = 1, AgentName = "LocalClassifierAgent", ModelName = "local" },
                new AgentStepLog { StepOrder = 2, AgentName = "LocalComplianceAuditorAgent", ModelName = "local" }
            ]
        };
        db.Documents.Add(doc);
        db.DocumentFiles.Add(new DocumentFile { DocumentId = doc.Id, Content = [0x25, 0x50, 0x44, 0x46] });
        await db.SaveChangesAsync();
        return doc.Id;
    }

    private sealed class ConcurrentLegalHoldBeforeDeleteInterceptor(Guid documentId) : DbCommandInterceptor
    {
        public bool Injected { get; private set; }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            System.Data.Common.DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (!Injected &&
                command.CommandText.Contains("DELETE FROM \"insurance_documents\"", StringComparison.OrdinalIgnoreCase) &&
                command.Connection is not null)
            {
                Injected = true;
                await using var holdCmd = command.Connection.CreateCommand();
                holdCmd.Transaction = command.Transaction;
                holdCmd.CommandText = "UPDATE \"insurance_documents\" SET \"LegalHold\" = 1 WHERE \"Id\" = @id";
                var p = holdCmd.CreateParameter();
                p.ParameterName = "@id";
                p.Value = documentId.ToString().ToUpperInvariant();
                holdCmd.Parameters.Add(p);
                await holdCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            return await base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class FailAuditLogSaveInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context is not null &&
                eventData.Context.ChangeTracker.Entries<AuditLog>().Any(e => e.State == EntityState.Added))
            {
                throw new InvalidOperationException("Simulated audit log write failure.");
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
