using System.Net;
using System.Net.Http.Json;
using MesLocalLlm.Api.Workers;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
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
/// POST /api/documents/{id}/frontier-escalate must refuse documents whose local processing has not
/// completed, on the server and not only in the admin panel.
/// </summary>
public sealed class FrontierEscalateEndpointTests
{
    [Theory]
    [InlineData(ProcessingStatus.Queued)]
    [InlineData(ProcessingStatus.Processing)]
    [InlineData(ProcessingStatus.Failed)]
    public async Task Escalate_DocumentNotCompleted_Returns409_AndNothingLeavesTheNetwork(ProcessingStatus status)
    {
        await using var factory = new EscalateTestFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true, AllowAutoRedirect = false });
        var setup = await client.PostAsJsonAsync("/api/auth/setup", new { username = "admin_root", password = "AdminPassword123!" });
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);

        var docId = Guid.NewGuid();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Documents.Add(new InsuranceDocument
            {
                Id = docId,
                FileName = "not-finished.pdf",
                Sha256Hash = Guid.NewGuid().ToString("N"),
                ExtractedText = "Sigortalı: Ali Veli",
                PageCount = 1,
                TeamId = "default",
                Status = status
            });
            await db.SaveChangesAsync();
        }

        var res = await client.PostAsJsonAsync($"/api/documents/{docId}/frontier-escalate", new
        {
            contentDigest = "any",
            policyVersion = "any",
            egressPolicy = "AllowFrontier"
        });

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Contains("local processing has completed", await res.Content.ReadAsStringAsync());

        using var verifyScope = factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var doc = await verifyDb.Documents.AsNoTracking().SingleAsync(d => d.Id == docId);
        Assert.False(doc.DataLeftNetwork);
        Assert.False(doc.FrontierEscalationExecuted);
    }

    private sealed class EscalateTestFactory : WebApplicationFactory<Program>
    {
        private readonly string _connectionString;
        private readonly SqliteConnection _keepAlive;

        public EscalateTestFactory()
        {
            _connectionString = $"Data Source=mes_escalate_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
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
                foreach (var descriptor in services
                             .Where(d => d.ServiceType.IsGenericType &&
                                         d.ServiceType.GenericTypeArguments.Contains(typeof(AppDbContext)))
                             .ToList())
                {
                    services.Remove(descriptor);
                }

                foreach (var descriptor in services
                             .Where(d => d.ServiceType == typeof(IHostedService) &&
                                         d.ImplementationType == typeof(DocumentProcessingWorker))
                             .ToList())
                {
                    services.Remove(descriptor);
                }

                services.AddDbContext<AppDbContext>(options => options.UseSqlite(_connectionString));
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
}
