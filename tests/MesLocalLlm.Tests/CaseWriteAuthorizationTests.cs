using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using MesLocalLlm.Api.Endpoints;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Core.Scenarios;
using MesLocalLlm.Infrastructure.Data;
using MesLocalLlm.Infrastructure.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace MesLocalLlm.Tests;

public sealed class CaseWriteAuthorizationTests : IAsyncLifetime
{
    private TestDatabase _database = null!;
    private SpyDocumentWorkflow _workflow = null!;
    private WebApplication _app = null!;
    private Uri _baseAddress = null!;

    public async Task InitializeAsync()
    {
        _database = new TestDatabase();
        _workflow = new SpyDocumentWorkflow(_database);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Testing"
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        builder.Services.AddScoped(_ => _database.CreateContext());
        builder.Services.AddSingleton<IScenarioRegistry, TestScenarioRegistry>();
        builder.Services.AddSingleton<IPdfTextExtractor, PdfPigTextExtractor>();
        builder.Services.AddSingleton<IOcrService, StubOcrService>();
        builder.Services.AddSingleton<UploadLockPool>();
        builder.Services.AddScoped<IDocumentUploadRegistrationService, DocumentUploadRegistrationService>();
        builder.Services.AddSingleton<IDocumentWorkflow>(_workflow);

        builder.Services
            .AddAuthentication(TestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapGroup("/api").MapCaseEndpoints();

        await _app.StartAsync();

        var server = _app.Services.GetRequiredService<IServer>();
        var addresses = server.Features.Get<IServerAddressesFeature>()!.Addresses;
        _baseAddress = new Uri(addresses.First());
    }

    public async Task DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        _database.Dispose();
    }

    [Fact]
    public async Task CrossTeamSpecialist_AndAuditor_Receive403_WithZeroWrites_AcrossAllCaseMutations()
    {
        var (caseId, evidenceId) = await SeedTeamACaseAsync(processingStatus: ProcessingStatus.Queued);

        using var teamBClient = CreateClient("spec-b", UserRole.Specialist, "team-b");
        using var auditorClient = CreateClient("auditor-1", UserRole.Auditor, "team-a");

        // Control check: GET /api/cases/{id} returns 403 for team-b Specialist and 200 for Auditor.
        Assert.Equal(HttpStatusCode.Forbidden, (await teamBClient.GetAsync($"/api/cases/{caseId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await auditorClient.GetAsync($"/api/cases/{caseId}")).StatusCode);

        var initialDocCount = await CountAsync(db => db.Documents.CountAsync());
        var initialCaseDocCount = await CountAsync(db => db.CaseDocuments.CountAsync());
        var initialAuditCount = await CountAsync(db => db.AuditLogs.CountAsync());

        foreach (var client in new[] { teamBClient, auditorClient })
        {
            var docResp = await UploadCasePdfAsync(client, caseId, "adjuster_report", "unauthorized-marker.pdf", "Inert marker");
            Assert.Equal(HttpStatusCode.Forbidden, docResp.StatusCode);

            var analyzeResp = await client.PostAsync($"/api/cases/{caseId}/analyze", content: null);
            Assert.Equal(HttpStatusCode.Forbidden, analyzeResp.StatusCode);

            var patchResp = await client.PatchAsJsonAsync(
                $"/api/cases/{caseId}/fields/{evidenceId}",
                new { rawValue = "999999 TRY", unit = (string?)null, currency = "TRY", reason = "unauthorized verification marker" });
            Assert.Equal(HttpStatusCode.Forbidden, patchResp.StatusCode);

            // Even with invalid decision or unanalyzed case state, /review must return 403 (not 400/409).
            var reviewInvalidResp = await client.PostAsJsonAsync(
                $"/api/cases/{caseId}/review",
                new { decision = "NotARealDecision", note = "" });
            Assert.Equal(HttpStatusCode.Forbidden, reviewInvalidResp.StatusCode);

            var reviewUnanalyzedResp = await client.PostAsJsonAsync(
                $"/api/cases/{caseId}/review",
                new { decision = "Approved", note = "attempting state probe" });
            Assert.Equal(HttpStatusCode.Forbidden, reviewUnanalyzedResp.StatusCode);
        }

        // Zero database writes and zero workflow invocations.
        Assert.Equal(initialDocCount, await CountAsync(db => db.Documents.CountAsync()));
        Assert.Equal(initialCaseDocCount, await CountAsync(db => db.CaseDocuments.CountAsync()));
        Assert.Equal(initialAuditCount, await CountAsync(db => db.AuditLogs.CountAsync()));
        Assert.Empty(_workflow.AnalyzeCalls);
        Assert.Empty(_workflow.CorrectFieldCalls);

        using var verifyDb = _database.CreateContext();
        var unchangedEvidence = await verifyDb.CaseFieldEvidences.AsNoTracking().SingleAsync(e => e.Id == evidenceId);
        Assert.Equal("15000 TRY", unchangedEvidence.RawValue);
    }

    [Fact]
    public async Task SameTeamSpecialist_CanAttachAnalyzeAndEditFields_AndDocumentInheritsCaseTeamAndUploader()
    {
        var (caseId, evidenceId) = await SeedTeamACaseAsync(processingStatus: ProcessingStatus.Completed);

        using var teamAClient = CreateClient("spec-a", UserRole.Specialist, "team-a");

        var docResp = await UploadCasePdfAsync(teamAClient, caseId, "adjuster_report", "team-a-report.pdf", "Adjuster report text");
        Assert.Equal(HttpStatusCode.Created, docResp.StatusCode);

        using (var db = _database.CreateContext())
        {
            var uploadedDoc = await db.Documents
                .AsNoTracking()
                .SingleAsync(d => d.FileName == "team-a-report.pdf");
            Assert.Equal("team-a", uploadedDoc.TeamId);
            Assert.Equal("spec-a", uploadedDoc.UploadedBy);

            var attachAudit = await db.AuditLogs
                .AsNoTracking()
                .SingleAsync(a => a.EventType == "CaseDocumentAttached" && a.DocumentId == uploadedDoc.Id);
            Assert.Equal("spec-a", attachAudit.Actor);
        }

        var analyzeResp = await teamAClient.PostAsync($"/api/cases/{caseId}/analyze", content: null);
        Assert.Equal(HttpStatusCode.OK, analyzeResp.StatusCode);
        Assert.Contains(_workflow.AnalyzeCalls, call => call.CaseId == caseId && call.Actor == "spec-a");

        var patchResp = await teamAClient.PatchAsJsonAsync(
            $"/api/cases/{caseId}/fields/{evidenceId}",
            new { rawValue = "16500 TRY", unit = (string?)null, currency = "TRY", reason = "Verified invoice total" });
        Assert.Equal(HttpStatusCode.OK, patchResp.StatusCode);
        Assert.Contains(_workflow.CorrectFieldCalls, call =>
            call.CaseId == caseId && call.EvidenceId == evidenceId && call.Actor == "spec-a");
    }

    [Fact]
    public async Task Admin_CanMutateCrossTeamCase_AndAttachedDocumentInheritsCaseTeam()
    {
        var (caseId, evidenceId) = await SeedTeamACaseAsync(processingStatus: ProcessingStatus.Completed);

        using var adminClient = CreateClient("admin-1", UserRole.Admin, "team-admin");

        var docResp = await UploadCasePdfAsync(adminClient, caseId, "adjuster_report", "admin-attachment.pdf", "Admin report text");
        Assert.Equal(HttpStatusCode.Created, docResp.StatusCode);

        using (var db = _database.CreateContext())
        {
            var uploadedDoc = await db.Documents
                .AsNoTracking()
                .SingleAsync(d => d.FileName == "admin-attachment.pdf");
            // Document must inherit the target case's TeamId ("team-a"), not the Admin's own team ("team-admin").
            Assert.Equal("team-a", uploadedDoc.TeamId);
            Assert.Equal("admin-1", uploadedDoc.UploadedBy);

            var attachAudit = await db.AuditLogs
                .AsNoTracking()
                .SingleAsync(a => a.EventType == "CaseDocumentAttached" && a.DocumentId == uploadedDoc.Id);
            Assert.Equal("admin-1", attachAudit.Actor);
        }

        var analyzeResp = await adminClient.PostAsync($"/api/cases/{caseId}/analyze", content: null);
        Assert.Equal(HttpStatusCode.OK, analyzeResp.StatusCode);
        Assert.Contains(_workflow.AnalyzeCalls, call => call.CaseId == caseId && call.Actor == "admin-1");

        var patchResp = await adminClient.PatchAsJsonAsync(
            $"/api/cases/{caseId}/fields/{evidenceId}",
            new { rawValue = "17000 TRY", unit = (string?)null, currency = "TRY", reason = "Admin correction" });
        Assert.Equal(HttpStatusCode.OK, patchResp.StatusCode);
        Assert.Contains(_workflow.CorrectFieldCalls, call =>
            call.CaseId == caseId && call.EvidenceId == evidenceId && call.Actor == "admin-1");
    }

    [Fact]
    public async Task Attach_ReplayingAnotherTeamsIdempotencyKey_NeverMovesThatDocumentIntoTheCase()
    {
        var (caseId, _) = await SeedTeamACaseAsync(processingStatus: ProcessingStatus.Completed);
        Guid teamBDocId;
        using (var db = _database.CreateContext())
        {
            var teamBDoc = new InsuranceDocument
            {
                FileName = "team-b-private.pdf",
                Sha256Hash = Guid.NewGuid().ToString("N"),
                ExtractedText = "Team B private text",
                PageCount = 1,
                TeamId = "team-b",
                UploadedBy = "spec-b",
                IdempotencyKey = "shared-key-1",
                Status = ProcessingStatus.Completed
            };
            db.Documents.Add(teamBDoc);
            await db.SaveChangesAsync();
            teamBDocId = teamBDoc.Id;
        }

        using var teamAClient = CreateClient("spec-a", UserRole.Specialist, "team-a");
        var resp = await UploadCasePdfAsync(teamAClient, caseId, "adjuster_report", "team-a.pdf", "Team A text", "shared-key-1");

        // Refused while keys are global; once keys are scoped per team the key simply creates a new team-a document.
        Assert.Contains(resp.StatusCode, new[] { HttpStatusCode.Forbidden, HttpStatusCode.Created });
        using var verify = _database.CreateContext();
        var unchanged = await verify.Documents.AsNoTracking().SingleAsync(d => d.Id == teamBDocId);
        Assert.Equal("team-b", unchanged.TeamId);
        Assert.Equal("spec-b", unchanged.UploadedBy);
        Assert.False(await verify.CaseDocuments.AnyAsync(cd => cd.DocumentId == teamBDocId));
    }

    [Fact]
    public async Task MissingCase_Returns404_AcrossAllMutationEndpoints()
    {
        var missingCaseId = Guid.NewGuid();
        var missingEvidenceId = Guid.NewGuid();
        using var adminClient = CreateClient("admin-1", UserRole.Admin, "team-a");

        var docResp = await UploadCasePdfAsync(adminClient, missingCaseId, "adjuster_report", "missing.pdf", "Text");
        Assert.Equal(HttpStatusCode.NotFound, docResp.StatusCode);

        var analyzeResp = await adminClient.PostAsync($"/api/cases/{missingCaseId}/analyze", content: null);
        Assert.Equal(HttpStatusCode.NotFound, analyzeResp.StatusCode);

        var patchResp = await adminClient.PatchAsJsonAsync(
            $"/api/cases/{missingCaseId}/fields/{missingEvidenceId}",
            new { rawValue = "100 TRY", unit = (string?)null, currency = "TRY", reason = "Correction" });
        Assert.Equal(HttpStatusCode.NotFound, patchResp.StatusCode);

        var reviewResp = await adminClient.PostAsJsonAsync(
            $"/api/cases/{missingCaseId}/review",
            new { decision = "Approved", note = "Ok" });
        Assert.Equal(HttpStatusCode.NotFound, reviewResp.StatusCode);
    }

    private HttpClient CreateClient(string username, UserRole role, string teamId)
    {
        var client = new HttpClient { BaseAddress = _baseAddress };
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, username);
        client.DefaultRequestHeaders.Add(TestAuthHandler.RoleHeader, role.ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.TeamHeader, teamId);
        return client;
    }

    private async Task<(Guid CaseId, Guid EvidenceId)> SeedTeamACaseAsync(ProcessingStatus processingStatus)
    {
        using var db = _database.CreateContext();

        var existingDoc = new InsuranceDocument
        {
            FileName = "seed-policy.pdf",
            Sha256Hash = Guid.NewGuid().ToString("N"),
            ExtractedText = "Policy text",
            PageCount = 1,
            TeamId = "team-a",
            UploadedBy = "seed-user",
            Status = ProcessingStatus.Completed
        };

        var reviewCase = new ReviewCase
        {
            Title = "Team A Claim Case",
            ScenarioId = "insurance.claim",
            ScenarioVersion = "v1",
            TeamId = "team-a",
            CreatedBy = "seed-user",
            ProcessingStatus = processingStatus,
            EvaluationOutcome = RuleOutcome.Pass
        };

        var caseDoc = new CaseDocument
        {
            CaseId = reviewCase.Id,
            DocumentId = existingDoc.Id,
            Role = "policy",
            DisplayOrder = 1
        };

        var evidence = new CaseFieldEvidence
        {
            CaseId = reviewCase.Id,
            DocumentId = existingDoc.Id,
            Role = "policy",
            FieldKey = "claim_amount",
            RawValue = "15000 TRY",
            NormalizedNumber = 15000m,
            Currency = "TRY",
            PageNumber = 1,
            Quote = "Claim: 15000 TRY"
        };

        db.Documents.Add(existingDoc);
        db.Cases.Add(reviewCase);
        db.CaseDocuments.Add(caseDoc);
        db.CaseFieldEvidences.Add(evidence);
        await db.SaveChangesAsync();

        return (reviewCase.Id, evidence.Id);
    }

    private async Task<int> CountAsync(Func<AppDbContext, Task<int>> query)
    {
        using var db = _database.CreateContext();
        return await query(db);
    }

    private static async Task<HttpResponseMessage> UploadCasePdfAsync(
        HttpClient client,
        Guid caseId,
        string role,
        string fileName,
        string pdfText,
        string? idempotencyKey = null)
    {
        var pdfBytes = BuildMinimalPdf(pdfText);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(role), "role");
        var fileContent = new ByteArrayContent(pdfBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(fileContent, "file", fileName);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/cases/{caseId}/documents") { Content = form };
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await client.SendAsync(request);
    }

    private static byte[] BuildMinimalPdf(string text)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(PageSize.A4);
        page.AddText(text, 12, new PdfPoint(50, 700), font);
        return builder.Build();
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "TestAuth";
        public const string UserHeader = "X-Test-User";
        public const string RoleHeader = "X-Test-Role";
        public const string TeamHeader = "X-Test-Team";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(UserHeader, out var userValues) || string.IsNullOrWhiteSpace(userValues))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var username = userValues.ToString();
            var role = Request.Headers.TryGetValue(RoleHeader, out var roleValues) ? roleValues.ToString() : nameof(UserRole.Specialist);
            var team = Request.Headers.TryGetValue(TeamHeader, out var teamValues) ? teamValues.ToString() : "default";

            var claims = new[]
            {
                new Claim(ClaimTypes.Name, username),
                new Claim(ClaimTypes.Role, role),
                new Claim(GovernanceEndpoints.TeamClaim, team)
            };

            var identity = new ClaimsIdentity(claims, SchemeName);
            var principal = new ClaimsPrincipal(identity);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
        }

        protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
        {
            Response.StatusCode = (int)HttpStatusCode.Forbidden;
            return Task.CompletedTask;
        }
    }

    private sealed class TestScenarioRegistry : IScenarioRegistry
    {
        private static readonly ScenarioDefinition InsuranceClaim = new()
        {
            Id = "insurance.claim",
            Version = "v1",
            Name = "Insurance Claim",
            Description = "Test scenario",
            Roles =
            [
                new ScenarioRoleDefinition { Id = "policy", Label = "Policy", MinCount = 1, MaxCount = 2 },
                new ScenarioRoleDefinition { Id = "adjuster_report", Label = "Adjuster Report", MinCount = 0, MaxCount = 5 }
            ]
        };

        public IReadOnlyList<ScenarioDefinition> GetActiveScenarios() => [InsuranceClaim];

        public ScenarioDefinition? GetScenario(string id, string? version = null) =>
            string.Equals(id, InsuranceClaim.Id, StringComparison.OrdinalIgnoreCase) &&
            (version is null || string.Equals(version, InsuranceClaim.Version, StringComparison.OrdinalIgnoreCase))
                ? InsuranceClaim
                : null;

        public IReadOnlyList<ScenarioLoadError> GetLoadErrors() => [];
    }

    private sealed class StubOcrService : IOcrService
    {
        public bool IsAvailable => false;

        public Task<IReadOnlyDictionary<int, string>> RecognizeAsync(
            byte[] pdf,
            IReadOnlyList<int> pageNumbers,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<int, string>>(new Dictionary<int, string>());
    }

    private sealed class SpyDocumentWorkflow(TestDatabase database) : IDocumentWorkflow
    {
        public List<(Guid CaseId, string? Actor)> AnalyzeCalls { get; } = [];
        public List<(Guid CaseId, Guid EvidenceId, string Actor, string Reason)> CorrectFieldCalls { get; } = [];

        public async Task<ReviewCase> AnalyzeCaseAsync(Guid caseId, string? actor = null, CancellationToken cancellationToken = default)
        {
            AnalyzeCalls.Add((caseId, actor));
            using var db = database.CreateContext();
            return await db.Cases.FirstAsync(c => c.Id == caseId, cancellationToken);
        }

        public async Task<ReviewCase> CorrectFieldAndReevaluateAsync(
            Guid caseId,
            Guid evidenceId,
            string? newRawValue,
            string? newUnit,
            string? newCurrency,
            string actor,
            string reason,
            CancellationToken cancellationToken = default)
        {
            CorrectFieldCalls.Add((caseId, evidenceId, actor, reason));
            using var db = database.CreateContext();
            var evidence = await db.CaseFieldEvidences.FirstAsync(e => e.Id == evidenceId && e.CaseId == caseId, cancellationToken);
            evidence.RawValue = newRawValue;
            evidence.Unit = newUnit;
            evidence.Currency = newCurrency;
            evidence.IsOverridden = true;
            evidence.OverriddenBy = actor;
            evidence.OverrideReason = reason;
            await db.SaveChangesAsync(cancellationToken);
            return await db.Cases.FirstAsync(c => c.Id == caseId, cancellationToken);
        }
    }
}
