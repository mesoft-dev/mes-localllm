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

    private static async Task<Guid> SeedDocumentWithPdfAndStepsAsync(
        TestDatabase fixture,
        string extractedText,
        ProcessingStatus status = ProcessingStatus.Completed)
    {
        await using var db = fixture.CreateContext();
        var doc = new InsuranceDocument
        {
            FileName = "sample_policy.pdf",
            Sha256Hash = "abc123",
            ExtractedText = extractedText,
            Status = status,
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
