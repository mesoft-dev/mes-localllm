using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MesLocalLlm.Api.Workers;
using MesLocalLlm.Infrastructure.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace MesLocalLlm.Tests;

/// <summary>
/// Endpoint-level authorization tests for GET /api/logs verifying CanReadAuditLogs enforcement
/// across unauthenticated, Specialist, Admin, and Auditor sessions.
/// </summary>
public sealed class AuditLogsEndpointAuthorizationTests
{
    private sealed class AuditLogsTestFactory : WebApplicationFactory<Program>
    {
        private readonly string _connectionString;
        private readonly SqliteConnection _keepAlive;

        public AuditLogsTestFactory()
        {
            var dbName = $"mes_api_auth_{Guid.NewGuid():N}";
            _connectionString = $"Data Source={dbName};Mode=Memory;Cache=Shared";
            _keepAlive = new SqliteConnection(_connectionString);
            _keepAlive.Open();
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseTestConnectionString();
            builder.UseEnvironment("Testing");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.RemoveAll<AppDbContext>();
                var efConfigDescriptors = services
                    .Where(d => d.ServiceType.IsGenericType &&
                                d.ServiceType.GenericTypeArguments.Contains(typeof(AppDbContext)))
                    .ToList();
                foreach (var descriptor in efConfigDescriptors)
                {
                    services.Remove(descriptor);
                }

                // Remove background polling worker so tests remain deterministic and quiet.
                var workerDescriptors = services
                    .Where(d => d.ServiceType == typeof(IHostedService) &&
                                d.ImplementationType == typeof(DocumentProcessingWorker))
                    .ToList();
                foreach (var descriptor in workerDescriptors)
                {
                    services.Remove(descriptor);
                }

                services.AddDbContext<AppDbContext>(options =>
                    options.UseSqlite(_connectionString));
            });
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

    private static HttpClient CreateCookieClient(WebApplicationFactory<Program> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

    private static async Task<HttpClient> SetupAndSignInAdminAsync(WebApplicationFactory<Program> factory)
    {
        var adminClient = CreateCookieClient(factory);
        var setupRes = await adminClient.PostAsJsonAsync("/api/auth/setup", new
        {
            username = "admin_root",
            password = "AdminPassword123!"
        });
        Assert.Equal(HttpStatusCode.OK, setupRes.StatusCode);
        return adminClient;
    }

    private static async Task CreateUserAsync(
        HttpClient adminClient,
        string username,
        string password,
        string role,
        string teamId)
    {
        var res = await adminClient.PostAsJsonAsync("/api/users", new
        {
            username,
            password,
            role,
            teamId
        });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
    }

    private static async Task<HttpClient> SignInAsAsync(
        WebApplicationFactory<Program> factory,
        string username,
        string password)
    {
        var client = CreateCookieClient(factory);
        var loginRes = await client.PostAsJsonAsync("/api/auth/login", new
        {
            username,
            password
        });
        Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);
        return client;
    }

    [Fact]
    public async Task GetLogs_Unauthenticated_Returns401Unauthorized()
    {
        using var factory = new AuditLogsTestFactory();
        using var client = CreateCookieClient(factory);

        var res = await client.GetAsync("/api/logs?take=50");

        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task GetLogs_Specialist_Returns403Forbidden()
    {
        using var factory = new AuditLogsTestFactory();
        using var adminClient = await SetupAndSignInAdminAsync(factory);

        // Create Specialist on team-alpha and a canary user on team-beta whose creation is logged globally.
        await CreateUserAsync(adminClient, "spec_alpha", "SpecAlphaPass123!", "Specialist", "team-alpha");
        await CreateUserAsync(adminClient, "canary_beta_user", "CanaryBetaPass123!", "Specialist", "team-beta");

        using var specialistClient = await SignInAsAsync(factory, "spec_alpha", "SpecAlphaPass123!");

        // Sanity check: sibling CanReadAuditLogs endpoint also forbids Specialist.
        var retentionRes = await specialistClient.GetAsync("/api/retention/policy");
        Assert.Equal(HttpStatusCode.Forbidden, retentionRes.StatusCode);

        // Target check: GET /api/logs must return 403 Forbidden for Specialist.
        var logsRes = await specialistClient.GetAsync("/api/logs?take=50");
        Assert.Equal(HttpStatusCode.Forbidden, logsRes.StatusCode);
    }

    [Fact]
    public async Task GetLogs_AdminAndAuditor_Returns200OkWithAuditEntries()
    {
        using var factory = new AuditLogsTestFactory();
        using var adminClient = await SetupAndSignInAdminAsync(factory);

        await CreateUserAsync(adminClient, "auditor_one", "AuditorPass123!", "Auditor", "team-alpha");
        await CreateUserAsync(adminClient, "canary_beta_user", "CanaryBetaPass123!", "Specialist", "team-beta");

        // Admin receives 200 OK with audit entries.
        var adminLogsRes = await adminClient.GetAsync("/api/logs?take=50");
        Assert.Equal(HttpStatusCode.OK, adminLogsRes.StatusCode);
        var adminLogs = await adminLogsRes.Content.ReadFromJsonAsync<JsonElement[]>();
        Assert.NotNull(adminLogs);
        Assert.NotEmpty(adminLogs);

        // Auditor receives 200 OK with audit entries.
        using var auditorClient = await SignInAsAsync(factory, "auditor_one", "AuditorPass123!");
        var auditorLogsRes = await auditorClient.GetAsync("/api/logs?take=50");
        Assert.Equal(HttpStatusCode.OK, auditorLogsRes.StatusCode);
        var auditorLogs = await auditorLogsRes.Content.ReadFromJsonAsync<JsonElement[]>();
        Assert.NotNull(auditorLogs);
        Assert.NotEmpty(auditorLogs);
    }
}
