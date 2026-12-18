using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using MesLocalLlm.Api.Endpoints;
using MesLocalLlm.Api.Workers;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Security;
using MesLocalLlm.Infrastructure.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MesLocalLlm.Tests;

/// <summary>
/// G1 acceptance tests: 2 synthetic teams x 3 roles access matrix,
/// plus four-eyes high-risk approval ensuring no user can give both approvals and both actors are preserved.
/// </summary>
public sealed class GovernanceAndRbacTests
{
    [Theory]
    // Specialist on Team Alpha
    [InlineData(UserRole.Specialist, "team-alpha", "team-alpha", true, true, false, false)]
    [InlineData(UserRole.Specialist, "team-alpha", "team-beta", false, false, false, false)]
    // Specialist on Team Beta
    [InlineData(UserRole.Specialist, "team-beta", "team-beta", true, true, false, false)]
    [InlineData(UserRole.Specialist, "team-beta", "team-alpha", false, false, false, false)]
    // Admin across both teams
    [InlineData(UserRole.Admin, "team-alpha", "team-alpha", true, true, true, true)]
    [InlineData(UserRole.Admin, "team-alpha", "team-beta", true, true, true, true)]
    // Auditor read-only across both teams
    [InlineData(UserRole.Auditor, "team-alpha", "team-alpha", true, false, false, true)]
    [InlineData(UserRole.Auditor, "team-alpha", "team-beta", true, false, false, true)]
    public void AccessMatrix_TwoTeamsThreeRoles_EnforcesSeparationOfDuties(
        UserRole role,
        string actorTeam,
        string resourceTeam,
        bool expectedRead,
        bool expectedWrite,
        bool expectedManagePolicy,
        bool expectedAuditRead)
    {
        var actor = new ActorContext("user1", role, actorTeam);

        Assert.Equal(expectedRead, AccessControlRules.CanReadResource(actor, resourceTeam));
        Assert.Equal(expectedWrite, AccessControlRules.CanWriteResource(actor, resourceTeam));
        Assert.Equal(expectedManagePolicy, AccessControlRules.CanManagePoliciesAndUsers(actor));
        Assert.Equal(expectedAuditRead, AccessControlRules.CanReadAuditLogs(actor));
    }

    [Fact]
    public void HighRiskDocument_RequiresTwoDistinctReviewers_AndPreservesBothActors()
    {
        var doc = new InsuranceDocument
        {
            FileName = "high_risk_claim.pdf",
            TeamId = "team-alpha",
            RiskLevel = RiskLevel.High,
            ComplianceStatus = ComplianceStatus.NonCompliant,
            Status = ProcessingStatus.Completed
        };

        var specialist1 = new ActorContext("ayse", UserRole.Specialist, "team-alpha");
        var specialist2 = new ActorContext("mehmet", UserRole.Specialist, "team-alpha");
        var otherTeamSpecialist = new ActorContext("can", UserRole.Specialist, "team-beta");
        var auditor = new ActorContext("denetci", UserRole.Auditor, "team-alpha");
        var now = DateTimeOffset.UtcNow;

        // Auditor and other-team specialist are denied.
        Assert.NotNull(AccessControlRules.ApplyDocumentApproval(doc, auditor, "Trying to approve", now).Error);
        Assert.NotNull(AccessControlRules.ApplyDocumentApproval(doc, otherTeamSpecialist, "Cross-team approve", now).Error);

        // First approval by ayse: recorded, awaits second reviewer.
        var first = AccessControlRules.ApplyDocumentApproval(doc, specialist1, "Verified invoice breakdown", now);
        Assert.Null(first.Error);
        Assert.True(first.AwaitingSecondReviewer);
        Assert.False(first.CompletedFinalApproval);
        Assert.Equal(ReviewDecision.Pending, doc.ReviewDecision);
        Assert.Equal("ayse", doc.FirstApprovedBy);

        // Same user (ayse) CANNOT provide the second approval.
        var selfSecond = AccessControlRules.ApplyDocumentApproval(doc, specialist1, "Approving myself", now.AddMinutes(1));
        Assert.NotNull(selfSecond.Error);
        Assert.False(selfSecond.CompletedFinalApproval);
        Assert.Equal(ReviewDecision.Pending, doc.ReviewDecision);

        // Distinct user (mehmet) grants second approval -> completes and preserves both actors.
        var second = AccessControlRules.ApplyDocumentApproval(doc, specialist2, "Second review confirmed", now.AddMinutes(2));
        Assert.Null(second.Error);
        Assert.True(second.CompletedFinalApproval);
        Assert.False(second.AwaitingSecondReviewer);
        Assert.Equal(ReviewDecision.Approved, doc.ReviewDecision);
        Assert.Equal("ayse", doc.FirstApprovedBy);
        Assert.Equal("mehmet", doc.ReviewedBy);
    }

    [Fact]
    public void MismatchedCase_RequiresTwoDistinctReviewers()
    {
        var reviewCase = new ReviewCase
        {
            Title = "Hasar Dosyasi",
            ScenarioId = "insurance.claim",
            TeamId = "team-alpha",
            ProcessingStatus = ProcessingStatus.Completed,
            EvaluationOutcome = RuleOutcome.Mismatch
        };

        var s1 = new ActorContext("expert1", UserRole.Specialist, "team-alpha");
        var s2 = new ActorContext("expert2", UserRole.Specialist, "team-alpha");
        var now = DateTimeOffset.UtcNow;

        var first = AccessControlRules.ApplyCaseApproval(reviewCase, s1, "First review", now);
        Assert.True(first.AwaitingSecondReviewer);
        Assert.Equal(ReviewDecision.Pending, reviewCase.ReviewDecision);

        var same = AccessControlRules.ApplyCaseApproval(reviewCase, s1, "Retry self", now);
        Assert.NotNull(same.Error);

        var second = AccessControlRules.ApplyCaseApproval(reviewCase, s2, "Second review", now);
        Assert.True(second.CompletedFinalApproval);
        Assert.Equal(ReviewDecision.Approved, reviewCase.ReviewDecision);
        Assert.Equal("expert1", reviewCase.FirstApprovedBy);
        Assert.Equal("expert2", reviewCase.ReviewedBy);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DocumentFileDownload_SpecialistInOtherTeam_Returns403_WithoutLeakingFileExistenceOrBytes(bool hasStoredFile)
    {
        using var testDb = new TestDatabase();
        var docId = Guid.NewGuid();
        var pdfBytes = Encoding.UTF8.GetBytes("%PDF-1.4\n%team-a-secret\n%%EOF");

        await using (var seedDb = testDb.CreateContext())
        {
            seedDb.Documents.Add(new InsuranceDocument
            {
                Id = docId,
                FileName = "team_a_claim.pdf",
                TeamId = "team-a",
                Sha256Hash = "hash-a"
            });

            if (hasStoredFile)
            {
                seedDb.DocumentFiles.Add(new DocumentFile
                {
                    DocumentId = docId,
                    Content = pdfBytes
                });
            }

            await seedDb.SaveChangesAsync();
        }

        await using var db = testDb.CreateContext();
        var (statusCode, contentType, body, _) = await ExecuteDocumentFileDownloadAsync(
            docId,
            username: "spec-b",
            role: UserRole.Specialist,
            teamId: "team-b",
            db);

        Assert.Equal(StatusCodes.Status403Forbidden, statusCode);
        Assert.Null(contentType);
        Assert.Empty(body);
    }

    [Theory]
    [InlineData(UserRole.Specialist, "team-a")]
    [InlineData(UserRole.Admin, "team-b")]
    [InlineData(UserRole.Auditor, "team-b")]
    public async Task DocumentFileDownload_SameTeamSpecialistAdminAndAuditor_Returns200WithPdfBytes(
        UserRole role,
        string actorTeam)
    {
        using var testDb = new TestDatabase();
        var docId = Guid.NewGuid();
        var pdfBytes = Encoding.UTF8.GetBytes("%PDF-1.4\n%team-a-content\n%%EOF");

        await using (var seedDb = testDb.CreateContext())
        {
            seedDb.Documents.Add(new InsuranceDocument
            {
                Id = docId,
                FileName = "team_a_claim.pdf",
                TeamId = "team-a",
                Sha256Hash = "hash-a"
            });
            seedDb.DocumentFiles.Add(new DocumentFile
            {
                DocumentId = docId,
                Content = pdfBytes
            });
            await seedDb.SaveChangesAsync();
        }

        await using var db = testDb.CreateContext();
        var (statusCode, contentType, body, headers) = await ExecuteDocumentFileDownloadAsync(
            docId,
            username: "authorized-user",
            role: role,
            teamId: actorTeam,
            db);

        Assert.Equal(StatusCodes.Status200OK, statusCode);
        Assert.Equal("application/pdf", contentType);
        Assert.Equal(pdfBytes, body);
        Assert.Equal("nosniff", headers.XContentTypeOptions.ToString());
        Assert.Contains("frame-ancestors", headers.ContentSecurityPolicy.ToString());
        Assert.Contains("team_a_claim.pdf", headers.ContentDisposition.ToString());
    }

    [Fact]
    public async Task DocumentFileDownload_AuthorizedCallerWithMissingFileOrDocument_Returns404()
    {
        using var testDb = new TestDatabase();
        var docWithoutFileId = Guid.NewGuid();

        await using (var seedDb = testDb.CreateContext())
        {
            seedDb.Documents.Add(new InsuranceDocument
            {
                Id = docWithoutFileId,
                FileName = "legacy_claim.pdf",
                TeamId = "team-a",
                Sha256Hash = "hash-legacy"
            });
            await seedDb.SaveChangesAsync();
        }

        await using var db = testDb.CreateContext();

        var missingFileResult = await ExecuteDocumentFileDownloadAsync(
            docWithoutFileId,
            username: "spec-a",
            role: UserRole.Specialist,
            teamId: "team-a",
            db);
        Assert.Equal(StatusCodes.Status404NotFound, missingFileResult.StatusCode);

        var missingDocResult = await ExecuteDocumentFileDownloadAsync(
            Guid.NewGuid(),
            username: "spec-a",
            role: UserRole.Specialist,
            teamId: "team-a",
            db);
        Assert.Equal(StatusCodes.Status404NotFound, missingDocResult.StatusCode);
    }

    private static async Task<(int StatusCode, string? ContentType, byte[] Body, IHeaderDictionary Headers)>
        ExecuteDocumentFileDownloadAsync(
            Guid docId,
            string username,
            UserRole role,
            string teamId,
            Infrastructure.Data.AppDbContext db)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services
            .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.Events.OnRedirectToAccessDenied = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
            });

        await using var provider = services.BuildServiceProvider();
        using var bodyStream = new MemoryStream();

        var http = new DefaultHttpContext
        {
            RequestServices = provider,
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.Name, username),
                    new Claim(ClaimTypes.Role, role.ToString()),
                    new Claim(GovernanceEndpoints.TeamClaim, teamId)
                ],
                CookieAuthenticationDefaults.AuthenticationScheme))
        };
        http.Response.Body = bodyStream;

        var result = await Program.HandleDocumentFileDownloadAsync(
            docId,
            http,
            db,
            ["http://localhost:5173", "http://localhost:3000"],
            CancellationToken.None);

        await result.ExecuteAsync(http);

        return (http.Response.StatusCode, http.Response.ContentType, bodyStream.ToArray(), http.Response.Headers);
    }

    [Fact]
    public async Task ReviewEndpoints_CrossTeamSpecialist_ReceivesForbiddenInsteadOfStateErrors()
    {
        await using var factory = new ReviewEndpointTestFactory();
        var ids = await factory.SeedTeamAResourcesAsync();
        using var client = factory.CreateAuthenticatedClient("specialist-b", UserRole.Specialist, "team-b");

        var payload = new { decision = "Approved", note = "" };
        var r1 = await client.PostAsJsonAsync($"/api/documents/{ids.HighRiskDocId}/review", payload);
        var r2 = await client.PostAsJsonAsync($"/api/documents/{ids.QueuedDocId}/review", payload);
        var r3 = await client.PostAsJsonAsync($"/api/cases/{ids.MismatchCaseId}/review", payload);
        var r4 = await client.PostAsJsonAsync($"/api/cases/{ids.QueuedCaseId}/review", payload);

        Assert.Equal(HttpStatusCode.Forbidden, r1.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, r2.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, r3.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, r4.StatusCode);
    }

    [Fact]
    public async Task ReviewEndpoints_Auditor_ReceivesForbiddenWithoutProbingStateOrExistence()
    {
        await using var factory = new ReviewEndpointTestFactory();
        var ids = await factory.SeedTeamAResourcesAsync();
        using var client = factory.CreateAuthenticatedClient("auditor-a", UserRole.Auditor, "team-a");

        var payload = new { decision = "Approved", note = "" };
        var r1 = await client.PostAsJsonAsync($"/api/documents/{ids.HighRiskDocId}/review", payload);
        var r2 = await client.PostAsJsonAsync($"/api/documents/{ids.QueuedDocId}/review", payload);
        var r3 = await client.PostAsJsonAsync($"/api/documents/{Guid.NewGuid()}/review", payload);
        var r4 = await client.PostAsJsonAsync($"/api/cases/{ids.MismatchCaseId}/review", payload);
        var r5 = await client.PostAsJsonAsync($"/api/cases/{ids.QueuedCaseId}/review", payload);
        var r6 = await client.PostAsJsonAsync($"/api/cases/{Guid.NewGuid()}/review", payload);

        Assert.Equal(HttpStatusCode.Forbidden, r1.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, r2.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, r3.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, r4.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, r5.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, r6.StatusCode);
    }

    [Theory]
    [InlineData(UserRole.Specialist, "team-a")]
    [InlineData(UserRole.Admin, "team-b")]
    public async Task ReviewEndpoints_AuthorizedCaller_PreservesStateAndApprovalNoteValidation(
        UserRole role,
        string teamId)
    {
        await using var factory = new ReviewEndpointTestFactory();
        var ids = await factory.SeedTeamAResourcesAsync();
        using var client = factory.CreateAuthenticatedClient("reviewer-1", role, teamId);

        var payload = new { decision = "Approved", note = "" };
        var r1 = await client.PostAsJsonAsync($"/api/documents/{ids.HighRiskDocId}/review", payload);
        var r2 = await client.PostAsJsonAsync($"/api/documents/{ids.QueuedDocId}/review", payload);
        var r3 = await client.PostAsJsonAsync($"/api/cases/{ids.MismatchCaseId}/review", payload);
        var r4 = await client.PostAsJsonAsync($"/api/cases/{ids.QueuedCaseId}/review", payload);

        Assert.Equal(HttpStatusCode.BadRequest, r1.StatusCode);
        Assert.Contains("high-risk", await r1.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        Assert.Equal(HttpStatusCode.Conflict, r2.StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, r3.StatusCode);
        Assert.Contains("Mismatch", await r3.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        Assert.Equal(HttpStatusCode.Conflict, r4.StatusCode);
    }

    private sealed record SeededReviewIds(
        Guid HighRiskDocId,
        Guid QueuedDocId,
        Guid MismatchCaseId,
        Guid QueuedCaseId);

    private sealed class ReviewEndpointTestFactory : WebApplicationFactory<Program>
    {
        private const string TestScheme = "TestAuth";
        private readonly string _connectionString;
        private readonly SqliteConnection _keepAlive;

        public ReviewEndpointTestFactory()
        {
            var dbName = $"mes_review_authz_{Guid.NewGuid():N}";
            _connectionString = $"Data Source={dbName};Mode=Memory;Cache=Shared";
            _keepAlive = new SqliteConnection(_connectionString);
            _keepAlive.Open();
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseTestConnectionString();
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.RemoveAll<DbContextOptions>();
                services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();

                var workerDescriptors = services
                    .Where(d => d.ServiceType == typeof(IHostedService) &&
                                d.ImplementationType == typeof(DocumentProcessingWorker))
                    .ToList();
                foreach (var descriptor in workerDescriptors)
                {
                    services.Remove(descriptor);
                }

                services.AddDbContext<AppDbContext>(options => options.UseSqlite(_connectionString));

                services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = TestScheme;
                    options.DefaultChallengeScheme = TestScheme;
                    options.DefaultForbidScheme = TestScheme;
                }).AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestScheme, _ => { });
            });
        }

        public HttpClient CreateAuthenticatedClient(string username, UserRole role, string teamId)
        {
            var client = CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });
            client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, username);
            client.DefaultRequestHeaders.Add(TestAuthHandler.RoleHeader, role.ToString());
            client.DefaultRequestHeaders.Add(TestAuthHandler.TeamHeader, teamId);
            return client;
        }

        public async Task<SeededReviewIds> SeedTeamAResourcesAsync()
        {
            // Trigger host initialization so StartupState.DatabaseReady is true.
            _ = Services;

            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var highRiskDoc = new InsuranceDocument
            {
                FileName = "team_a_high_risk.pdf",
                TeamId = "team-a",
                Status = ProcessingStatus.Completed,
                RiskLevel = RiskLevel.High,
                ComplianceStatus = ComplianceStatus.NonCompliant,
                ExtractedText = "Sample extracted policy text."
            };
            var queuedDoc = new InsuranceDocument
            {
                FileName = "team_a_queued.pdf",
                TeamId = "team-a",
                Status = ProcessingStatus.Queued
            };
            var mismatchCase = new ReviewCase
            {
                Title = "Team A Mismatch Case",
                ScenarioId = "insurance.claim",
                TeamId = "team-a",
                ProcessingStatus = ProcessingStatus.Completed,
                EvaluationOutcome = RuleOutcome.Mismatch
            };
            var queuedCase = new ReviewCase
            {
                Title = "Team A Queued Case",
                ScenarioId = "insurance.claim",
                TeamId = "team-a",
                ProcessingStatus = ProcessingStatus.Queued
            };

            db.Documents.AddRange(highRiskDoc, queuedDoc);
            db.Cases.AddRange(mismatchCase, queuedCase);
            await db.SaveChangesAsync();

            return new SeededReviewIds(highRiskDoc.Id, queuedDoc.Id, mismatchCase.Id, queuedCase.Id);
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            await _keepAlive.DisposeAsync();
        }
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string UserHeader = "X-Test-User";
        public const string RoleHeader = "X-Test-Role";
        public const string TeamHeader = "X-Test-Team";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var username = Request.Headers[UserHeader].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(username))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var role = Request.Headers[RoleHeader].FirstOrDefault() ?? nameof(UserRole.Specialist);
            var team = Request.Headers[TeamHeader].FirstOrDefault() ?? "default";

            var claims = new[]
            {
                new Claim(ClaimTypes.Name, username),
                new Claim(ClaimTypes.Role, role),
                new Claim(GovernanceEndpoints.TeamClaim, team)
            };

            var identity = new ClaimsIdentity(claims, Scheme.Name);
            var principal = new ClaimsPrincipal(identity);
            var ticket = new AuthenticationTicket(principal, Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }
}
