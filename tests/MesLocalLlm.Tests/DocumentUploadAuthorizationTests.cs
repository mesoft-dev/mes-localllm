using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MesLocalLlm.Api.Workers;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Core.Security;
using MesLocalLlm.Infrastructure.Data;
using MesLocalLlm.Infrastructure.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace MesLocalLlm.Tests;

public sealed class DocumentUploadAuthorizationTests
{
    [Fact]
    public async Task RegisterAsync_PersistsTeamIdAndUploadedByAtomically()
    {
        using var fixture = new TestDatabase();
        var lockPool = new UploadLockPool();
        byte[] pdfBytes = [0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x34];

        await using var db = fixture.CreateContext();
        var service = new DocumentUploadRegistrationService(db, lockPool);

        var result = await service.RegisterAsync(new DocumentUploadRegistrationRequest(
            FileName: "team-a-claim.pdf",
            ContentType: "application/pdf",
            FileSizeBytes: pdfBytes.Length,
            Sha256Hash: "1111111111111111111111111111111111111111111111111111111111111111",
            ExtractedText: "Policy No: MSG-2026-K-100001",
            PageCount: 1,
            OcrPages: 0,
            UnreadPages: 0,
            PdfBytes: pdfBytes,
            IdempotencyKey: null,
            TeamId: "team-a",
            UploadedBy: "alice.teama"));

        Assert.False(result.IsIdempotentReplay);
        Assert.Equal("team-a", result.Document.TeamId);
        Assert.Equal("alice.teama", result.Document.UploadedBy);

        await using var verifyDb = fixture.CreateContext();
        var stored = await verifyDb.Documents.AsNoTracking().SingleAsync(d => d.Id == result.Document.Id);
        Assert.Equal("team-a", stored.TeamId);
        Assert.Equal("alice.teama", stored.UploadedBy);
    }

    [Fact]
    public async Task RegisterAsync_BlankTeamId_FallsBackToDefault()
    {
        using var fixture = new TestDatabase();
        var lockPool = new UploadLockPool();
        byte[] pdfBytes = [0x25, 0x50, 0x44, 0x46];

        await using var db = fixture.CreateContext();
        var service = new DocumentUploadRegistrationService(db, lockPool);

        var result = await service.RegisterAsync(new DocumentUploadRegistrationRequest(
            FileName: "default-team.pdf",
            ContentType: "application/pdf",
            FileSizeBytes: pdfBytes.Length,
            Sha256Hash: "2222222222222222222222222222222222222222222222222222222222222222",
            ExtractedText: "Policy No: MSG-2026-K-100002",
            PageCount: 1,
            OcrPages: 0,
            UnreadPages: 0,
            PdfBytes: pdfBytes,
            IdempotencyKey: null,
            TeamId: "   ",
            UploadedBy: "bob"));

        Assert.Equal("default", result.Document.TeamId);
        Assert.Equal("bob", result.Document.UploadedBy);
    }

    [Fact]
    public async Task SyncUpload_AuditorIsRejectedWith403_AndCreatesNoDocument()
    {
        await using var factory = new UploadApiFactory();
        await factory.SeedUsersAsync();

        using var auditorClient = await factory.CreateAuthenticatedClientAsync("auditor1", "AuditorPass123!");
        using var uploadResponse = await UploadPdfAsync(auditorClient, "/api/documents/upload", "auditor-test.pdf", "auditor-pdf-content");

        Assert.Equal(HttpStatusCode.Forbidden, uploadResponse.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(0, await db.Documents.CountAsync());
    }

    [Fact]
    public async Task SyncUpload_NonDefaultTeamSpecialist_PersistsOwnershipAndEnforcesTeamIsolation()
    {
        await using var factory = new UploadApiFactory();
        await factory.SeedUsersAsync();

        using var teamAClient = await factory.CreateAuthenticatedClientAsync("spec_teama", "TeamAPass123!");
        using var defaultTeamClient = await factory.CreateAuthenticatedClientAsync("spec_default", "DefaultPass123!");
        using var adminClient = await factory.CreateAuthenticatedClientAsync("admin1", "AdminPass123!");
        using var auditorClient = await factory.CreateAuthenticatedClientAsync("auditor1", "AuditorPass123!");

        using var uploadResponse = await UploadPdfAsync(teamAClient, "/api/documents/upload", "teama-claim.pdf", "team-a-pdf-content");
        Assert.Equal(HttpStatusCode.Created, uploadResponse.StatusCode);

        using var uploadJson = JsonDocument.Parse(await uploadResponse.Content.ReadAsStringAsync());
        var docId = uploadJson.RootElement.GetProperty("id").GetGuid();

        // Verify TeamId and UploadedBy were persisted in DB
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var doc = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == docId);
            Assert.Equal("team-a", doc.TeamId);
            Assert.Equal("spec_teama", doc.UploadedBy);
        }

        // team-a Specialist can read their own team's document (200)
        using var teamAGet = await teamAClient.GetAsync($"/api/documents/{docId}");
        Assert.Equal(HttpStatusCode.OK, teamAGet.StatusCode);

        // default team Specialist is blocked from reading team-a's document (403)
        using var defaultGet = await defaultTeamClient.GetAsync($"/api/documents/{docId}");
        Assert.Equal(HttpStatusCode.Forbidden, defaultGet.StatusCode);

        // Admin and Auditor keep cross-team read visibility (200)
        using var adminGet = await adminClient.GetAsync($"/api/documents/{docId}");
        Assert.Equal(HttpStatusCode.OK, adminGet.StatusCode);

        using var auditorGet = await auditorClient.GetAsync($"/api/documents/{docId}");
        Assert.Equal(HttpStatusCode.OK, auditorGet.StatusCode);
    }

    [Fact]
    public async Task SyncUpload_IdempotentReplay_BlocksCrossTeamDisclosure_AndAllowsSameTeamAndAdmin()
    {
        await using var factory = new UploadApiFactory();
        await factory.SeedUsersAsync();

        using var teamAClient = await factory.CreateAuthenticatedClientAsync("spec_teama", "TeamAPass123!");
        using var defaultTeamClient = await factory.CreateAuthenticatedClientAsync("spec_default", "DefaultPass123!");
        using var adminClient = await factory.CreateAuthenticatedClientAsync("admin1", "AdminPass123!");

        const string idempotencyKey = "sync-idem-key-001";

        using var firstUpload = await UploadPdfAsync(
            teamAClient,
            "/api/documents/upload",
            "teama-idem.pdf",
            "team-a-idem-content",
            idempotencyKey);
        Assert.Equal(HttpStatusCode.Created, firstUpload.StatusCode);
        using var firstJson = JsonDocument.Parse(await firstUpload.Content.ReadAsStringAsync());
        var docId = firstJson.RootElement.GetProperty("id").GetGuid();

        // Same team replay returns 200 OK with idempotentReplay = true
        using var sameTeamReplay = await UploadPdfAsync(
            teamAClient,
            "/api/documents/upload",
            "teama-idem.pdf",
            "team-a-idem-content",
            idempotencyKey);
        Assert.Equal(HttpStatusCode.OK, sameTeamReplay.StatusCode);
        using var replayJson = JsonDocument.Parse(await sameTeamReplay.Content.ReadAsStringAsync());
        Assert.Equal(docId, replayJson.RootElement.GetProperty("id").GetGuid());
        Assert.True(replayJson.RootElement.GetProperty("idempotentReplay").GetBoolean());

        // Idempotency keys are scoped per team (#30): another team reusing the key gets its own new
        // document and learns nothing about team-a's.
        using var crossTeamReplay = await UploadPdfAsync(
            defaultTeamClient,
            "/api/documents/upload",
            "other-team.pdf",
            "other-team-content",
            idempotencyKey);
        Assert.Equal(HttpStatusCode.Created, crossTeamReplay.StatusCode);
        using var crossJson = JsonDocument.Parse(await crossTeamReplay.Content.ReadAsStringAsync());
        Assert.NotEqual(docId, crossJson.RootElement.GetProperty("id").GetGuid());

        // The Admin (team "default") replays the key inside its own team: it gets the default team's
        // document from the request above, never team-a's.
        using var adminReplay = await UploadPdfAsync(
            adminClient,
            "/api/documents/upload",
            "teama-idem.pdf",
            "team-a-idem-content",
            idempotencyKey);
        Assert.Equal(HttpStatusCode.OK, adminReplay.StatusCode);
        using var adminJson = JsonDocument.Parse(await adminReplay.Content.ReadAsStringAsync());
        Assert.Equal(crossJson.RootElement.GetProperty("id").GetGuid(), adminJson.RootElement.GetProperty("id").GetGuid());
        Assert.NotEqual(docId, adminJson.RootElement.GetProperty("id").GetGuid());

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var original = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == docId);
        Assert.Equal("team-a", original.TeamId);
        Assert.Equal("spec_teama", original.UploadedBy);
    }

    [Fact]
    public async Task EnqueueUpload_PersistsTeamOwnershipAtomically_AndGuardsCrossTeamReplay()
    {
        await using var factory = new UploadApiFactory();
        await factory.SeedUsersAsync();

        using var teamAClient = await factory.CreateAuthenticatedClientAsync("spec_teama", "TeamAPass123!");
        using var defaultTeamClient = await factory.CreateAuthenticatedClientAsync("spec_default", "DefaultPass123!");

        const string idempotencyKey = "enqueue-idem-key-001";

        using var enqueueResponse = await UploadPdfAsync(
            teamAClient,
            "/api/documents/enqueue",
            "teama-queued.pdf",
            "team-a-queued-content",
            idempotencyKey);
        Assert.Equal(HttpStatusCode.Accepted, enqueueResponse.StatusCode);

        using var enqueueJson = JsonDocument.Parse(await enqueueResponse.Content.ReadAsStringAsync());
        var docId = enqueueJson.RootElement.GetProperty("documentId").GetGuid();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var doc = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == docId);
            Assert.Equal("team-a", doc.TeamId);
            Assert.Equal("spec_teama", doc.UploadedBy);
        }

        // Keys are scoped per team (#30): another team reusing the key queues its own document.
        using var crossTeamReplay = await UploadPdfAsync(
            defaultTeamClient,
            "/api/documents/enqueue",
            "other-queued.pdf",
            "other-queued-content",
            idempotencyKey);
        Assert.Equal(HttpStatusCode.Accepted, crossTeamReplay.StatusCode);
        using var crossJson = JsonDocument.Parse(await crossTeamReplay.Content.ReadAsStringAsync());
        Assert.NotEqual(docId, crossJson.RootElement.GetProperty("documentId").GetGuid());
    }

    private static async Task<HttpResponseMessage> UploadPdfAsync(
        HttpClient client,
        string path,
        string fileName,
        string contentSeed,
        string? idempotencyKey = null)
    {
        using var form = new MultipartFormDataContent();
        var bytes = Encoding.UTF8.GetBytes($"%PDF-1.4\n{contentSeed}\n");
        var fileContent = new ByteArrayContent(bytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(fileContent, "file", fileName);

        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = form };
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await client.SendAsync(request);
    }

    private sealed class UploadApiFactory : WebApplicationFactory<Program>
    {
        private readonly string _connectionString;
        private readonly SqliteConnection _keepAlive;

        public UploadApiFactory()
        {
            var dbName = $"mes_api_test_{Guid.NewGuid():N}";
            _connectionString = $"Data Source={dbName};Mode=Memory;Cache=Shared";
            _keepAlive = new SqliteConnection(_connectionString);
            _keepAlive.Open();
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseTestConnectionString();
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.RemoveAll<AppDbContext>();
                services.AddDbContext<AppDbContext>(options => options.UseSqlite(_connectionString));

                // Avoid background job polling interference during tests
                var workerDescriptors = services
                    .Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(DocumentProcessingWorker))
                    .ToList();
                foreach (var descriptor in workerDescriptors)
                {
                    services.Remove(descriptor);
                }

                services.RemoveAll<IPdfTextExtractor>();
                services.AddSingleton<IPdfTextExtractor, StubPdfTextExtractor>();

                services.RemoveAll<IInsuranceAgentWorkflow>();
                services.AddScoped<IInsuranceAgentWorkflow, StubInsuranceAgentWorkflow>();
            });
        }

        public async Task SeedUsersAsync()
        {
            // Trigger host startup & DB creation
            using var bootstrapClient = CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
            var setupResp = await bootstrapClient.PostAsJsonAsync("/api/auth/setup", new
            {
                username = "admin1",
                password = "AdminPass123!"
            });
            setupResp.EnsureSuccessStatusCode();

            var createUsers = new[]
            {
                new { username = "auditor1", password = "AuditorPass123!", role = "Auditor", teamId = "default" },
                new { username = "spec_teama", password = "TeamAPass123!", role = "Specialist", teamId = "team-a" },
                new { username = "spec_default", password = "DefaultPass123!", role = "Specialist", teamId = "default" }
            };

            foreach (var u in createUsers)
            {
                var resp = await bootstrapClient.PostAsJsonAsync("/api/users", u);
                resp.EnsureSuccessStatusCode();
            }
        }

        public async Task<HttpClient> CreateAuthenticatedClientAsync(string username, string password)
        {
            var client = CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
            var resp = await client.PostAsJsonAsync("/api/auth/login", new { username, password });
            resp.EnsureSuccessStatusCode();
            return client;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                _keepAlive.Dispose();
            }
        }
    }

    private sealed class StubPdfTextExtractor : IPdfTextExtractor
    {
        public PdfExtractionResult Extract(Stream pdfStream)
        {
            using var reader = new StreamReader(pdfStream, Encoding.UTF8, leaveOpen: true);
            var text = reader.ReadToEnd();
            return new PdfExtractionResult(text, 1, [text], [false]);
        }
    }

    private sealed class StubInsuranceAgentWorkflow(AppDbContext db) : IInsuranceAgentWorkflow
    {
        public async Task<InsuranceDocument> ProcessDocumentAsync(
            InsuranceDocument document,
            bool requestFrontierEscalation,
            DataEgressPolicy? overridePolicy,
            CancellationToken cancellationToken = default)
        {
            var tracked = await db.Documents.FirstAsync(d => d.Id == document.Id, cancellationToken);
            tracked.Status = ProcessingStatus.Completed;
            tracked.Summary = "Stub processed summary";
            tracked.ProcessedAtUtc = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            return tracked;
        }

        public Task<FrontierEscalationResult> ExecuteApprovedFrontierEscalationAsync(
            InsuranceDocument document,
            FrontierApprovalToken approval,
            DataEgressPolicy? overridePolicy = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Upload tests never escalate to the Frontier model.");
    }
}
