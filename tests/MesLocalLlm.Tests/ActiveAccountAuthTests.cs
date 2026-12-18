using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using MesLocalLlm.Api.Endpoints;
using MesLocalLlm.Core.DTOs;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Infrastructure.Data;
using MesLocalLlm.Infrastructure.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MesLocalLlm.Tests;

public sealed class ActiveAccountAuthTests
{
    private const string InitialPassword = "CorrectHorseBattery123!";
    private const string UpdatedPassword = "NewSecurePassword456!";

    [Fact]
    public async Task DeactivatedUser_WithPreviouslyValidCookie_Receives401OnProtectedEndpointAndClearsCookie()
    {
        await using var host = await AuthTestHost.CreateAsync();
        await host.SeedUserAsync("alice", InitialPassword, isActive: true);

        using var client = host.CreateClient();
        var loginResp = await client.PostAsJsonAsync("/api/auth/login", new Credentials("alice", InitialPassword));
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);

        var sessionCookie = ExtractSessionCookie(loginResp);
        Assert.NotNull(sessionCookie);

        // Sanity check: active user can access protected /api/documents endpoint.
        using (var activeReq = new HttpRequestMessage(HttpMethod.Get, "/api/documents"))
        {
            activeReq.Headers.Add("Cookie", sessionCookie);
            var activeResp = await client.SendAsync(activeReq);
            Assert.Equal(HttpStatusCode.OK, activeResp.StatusCode);
        }

        // Administrator deactivates account.
        await host.SetUserActiveAsync("alice", isActive: false);

        // Existing cookie must now fail with 401 and clear mes.session.
        using var deactivatedReq = new HttpRequestMessage(HttpMethod.Get, "/api/documents");
        deactivatedReq.Headers.Add("Cookie", sessionCookie);
        var deactivatedResp = await client.SendAsync(deactivatedReq);

        Assert.Equal(HttpStatusCode.Unauthorized, deactivatedResp.StatusCode);
        AssertCookieCleared(deactivatedResp);
    }

    [Fact]
    public async Task DeactivatedUser_LoginWithValidCredentials_ReturnsGeneric401NoCookieAndCountsThrottle()
    {
        await using var host = await AuthTestHost.CreateAsync();
        await host.SeedUserAsync("activeuser", InitialPassword, isActive: true);
        await host.SeedUserAsync("inactiveuser", InitialPassword, isActive: false);

        using var client = host.CreateClient();

        // Capture generic error payload for an invalid password on an active user for exact comparison.
        var wrongPasswordResp = await client.PostAsJsonAsync("/api/auth/login", new Credentials("activeuser", "WrongPassword123!"));
        Assert.Equal(HttpStatusCode.Unauthorized, wrongPasswordResp.StatusCode);
        var wrongPasswordBody = await wrongPasswordResp.Content.ReadAsStringAsync();

        // Deactivated user submitting valid credentials must get identical 401 body and no session cookie.
        var inactiveResp = await client.PostAsJsonAsync("/api/auth/login", new Credentials("inactiveuser", InitialPassword));
        Assert.Equal(HttpStatusCode.Unauthorized, inactiveResp.StatusCode);
        var inactiveBody = await inactiveResp.Content.ReadAsStringAsync();
        Assert.Equal(wrongPasswordBody, inactiveBody);
        Assert.Contains("Wrong user name or password.", inactiveBody);
        Assert.Null(ExtractSessionCookie(inactiveResp));

        // LoginThrottle must keep counting failed attempts for inactive accounts until locked (HTTP 429).
        for (var i = 1; i < LoginThrottle.MaxAttempts; i++)
        {
            var attempt = await client.PostAsJsonAsync("/api/auth/login", new Credentials("inactiveuser", InitialPassword));
            Assert.Equal(HttpStatusCode.Unauthorized, attempt.StatusCode);
        }

        var throttled = await client.PostAsJsonAsync("/api/auth/login", new Credentials("inactiveuser", InitialPassword));
        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);

        // Audit log recorded LoginFailed, never LoginSucceeded.
        using var db = host.CreateDbContext();
        var events = await db.AuditLogs
            .Where(a => a.Message.Contains("inactiveuser"))
            .Select(a => a.EventType)
            .ToListAsync();
        Assert.Contains("LoginFailed", events);
        Assert.DoesNotContain("LoginSucceeded", events);
    }

    [Fact]
    public async Task DeactivatedUser_PasswordChangeRequest_Returns401ClearsCookieAndDoesNotMutateAccount()
    {
        await using var host = await AuthTestHost.CreateAsync();
        await host.SeedUserAsync("bob", InitialPassword, isActive: true);

        using var client = host.CreateClient();
        var loginResp = await client.PostAsJsonAsync("/api/auth/login", new Credentials("bob", InitialPassword));
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
        var sessionCookie = ExtractSessionCookie(loginResp)!;

        // Deactivate account after session was issued.
        await host.SetUserActiveAsync("bob", isActive: false);

        string originalHash;
        string originalStamp;
        using (var db = host.CreateDbContext())
        {
            var before = await db.Users.SingleAsync(u => u.Username == "bob");
            originalHash = before.PasswordHash;
            originalStamp = before.SecurityStamp;
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/password")
        {
            Content = JsonContent.Create(new ChangePasswordRequest(InitialPassword, UpdatedPassword))
        };
        req.Headers.Add("Cookie", sessionCookie);

        var resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        AssertCookieCleared(resp);

        using (var db = host.CreateDbContext())
        {
            var after = await db.Users.SingleAsync(u => u.Username == "bob");
            Assert.Equal(originalHash, after.PasswordHash);
            Assert.Equal(originalStamp, after.SecurityStamp);
        }
    }

    [Fact]
    public async Task HandleChangePasswordAsync_DirectCallForInactiveUser_Returns401SignsOutAndPreservesCredentials()
    {
        using var testDb = new TestDatabase();
        using var db = testDb.CreateContext();
        var user = new AppUser
        {
            Username = "carol",
            PasswordHash = PasswordHasher.Hash(InitialPassword),
            Role = UserRole.Specialist,
            TeamId = "team-a",
            IsActive = false
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var originalHash = user.PasswordHash;
        var originalStamp = user.SecurityStamp;

        var fakeAuth = new RecordingAuthenticationService();
        var http = CreateHttpContext(fakeAuth, user.Username);

        var result = await AuthEndpoints.HandleChangePasswordAsync(
            new ChangePasswordRequest(InitialPassword, UpdatedPassword),
            http,
            db,
            new LoginThrottle(),
            CancellationToken.None);

        Assert.IsType<UnauthorizedHttpResult>(result);
        Assert.Equal(1, fakeAuth.SignOutCalls);
        Assert.Equal(0, fakeAuth.SignInCalls);

        using var verifyDb = testDb.CreateContext();
        var persisted = await verifyDb.Users.SingleAsync(u => u.Username == "carol");
        Assert.Equal(originalHash, persisted.PasswordHash);
        Assert.Equal(originalStamp, persisted.SecurityStamp);
    }

    [Fact]
    public async Task SignInAsync_RefusesInactiveUserAndIssuesCookieForActiveUser()
    {
        using var testDb = new TestDatabase();
        using var db = testDb.CreateContext();
        var inactive = new AppUser
        {
            Username = "disabled_user",
            PasswordHash = PasswordHasher.Hash(InitialPassword),
            Role = UserRole.Specialist,
            TeamId = "team-1",
            IsActive = false
        };
        var active = new AppUser
        {
            Username = "enabled_user",
            PasswordHash = PasswordHasher.Hash(InitialPassword),
            Role = UserRole.Admin,
            TeamId = "team-2",
            IsActive = true
        };
        db.Users.AddRange(inactive, active);
        await db.SaveChangesAsync();

        var inactiveAuth = new RecordingAuthenticationService();
        var inactiveSignedIn = await AuthEndpoints.SignInAsync(
            CreateHttpContext(inactiveAuth),
            db,
            inactive.Username,
            CancellationToken.None);

        Assert.False(inactiveSignedIn);
        Assert.Equal(0, inactiveAuth.SignInCalls);
        Assert.Null(inactiveAuth.LastPrincipal);

        var activeAuth = new RecordingAuthenticationService();
        var activeSignedIn = await AuthEndpoints.SignInAsync(
            CreateHttpContext(activeAuth),
            db,
            active.Username,
            CancellationToken.None);

        Assert.True(activeSignedIn);
        Assert.Equal(1, activeAuth.SignInCalls);
        Assert.NotNull(activeAuth.LastPrincipal);
        Assert.Equal(active.Id.ToString(), activeAuth.LastPrincipal!.FindFirstValue(ClaimTypes.NameIdentifier));
        Assert.Equal(active.Username, activeAuth.LastPrincipal!.FindFirstValue(ClaimTypes.Name));
        Assert.Equal(active.SecurityStamp, activeAuth.LastPrincipal!.FindFirstValue(AuthEndpoints.SecurityStampClaim));
    }

    [Fact]
    public async Task ActiveUser_CanSignInAccessDocumentsAndChangePasswordRotatingSecurityStamp()
    {
        await using var host = await AuthTestHost.CreateAsync();
        await host.SeedUserAsync("dave", InitialPassword, isActive: true);

        using var client = host.CreateClient();
        var loginResp = await client.PostAsJsonAsync("/api/auth/login", new Credentials("dave", InitialPassword));
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
        var oldCookie = ExtractSessionCookie(loginResp)!;

        // Access protected endpoint with initial cookie.
        using (var docsReq = new HttpRequestMessage(HttpMethod.Get, "/api/documents"))
        {
            docsReq.Headers.Add("Cookie", oldCookie);
            var docsResp = await client.SendAsync(docsReq);
            Assert.Equal(HttpStatusCode.OK, docsResp.StatusCode);
        }

        // Change password -> rotates SecurityStamp and issues a fresh cookie.
        using var pwReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/password")
        {
            Content = JsonContent.Create(new ChangePasswordRequest(InitialPassword, UpdatedPassword))
        };
        pwReq.Headers.Add("Cookie", oldCookie);
        var pwResp = await client.SendAsync(pwReq);
        Assert.Equal(HttpStatusCode.OK, pwResp.StatusCode);
        var newCookie = ExtractSessionCookie(pwResp);
        Assert.NotNull(newCookie);
        Assert.NotEqual(oldCookie, newCookie);

        // Old cookie is invalidated by SecurityStamp rotation.
        using (var oldCookieReq = new HttpRequestMessage(HttpMethod.Get, "/api/documents"))
        {
            oldCookieReq.Headers.Add("Cookie", oldCookie);
            var oldCookieResp = await client.SendAsync(oldCookieReq);
            Assert.Equal(HttpStatusCode.Unauthorized, oldCookieResp.StatusCode);
        }

        // Fresh cookie works.
        using (var newCookieReq = new HttpRequestMessage(HttpMethod.Get, "/api/documents"))
        {
            newCookieReq.Headers.Add("Cookie", newCookie);
            var newCookieResp = await client.SendAsync(newCookieReq);
            Assert.Equal(HttpStatusCode.OK, newCookieResp.StatusCode);
        }
    }

    private static string? ExtractSessionCookie(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var setCookies))
        {
            return null;
        }

        foreach (var header in setCookies)
        {
            if (header.StartsWith("mes.session=", StringComparison.Ordinal))
            {
                var cookiePair = header.Split(';', 2)[0];
                if (cookiePair.Length > "mes.session=".Length)
                {
                    return cookiePair;
                }
            }
        }

        return null;
    }

    private static void AssertCookieCleared(HttpResponseMessage response)
    {
        Assert.True(response.Headers.TryGetValues("Set-Cookie", out var setCookies));
        Assert.Contains(setCookies, header =>
            header.StartsWith("mes.session=;", StringComparison.Ordinal) ||
            (header.StartsWith("mes.session=", StringComparison.Ordinal) &&
             header.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase)));
    }

    private static DefaultHttpContext CreateHttpContext(IAuthenticationService authService, string? authenticatedUsername = null)
    {
        var services = new ServiceCollection()
            .AddSingleton(authService)
            .BuildServiceProvider();

        var http = new DefaultHttpContext
        {
            RequestServices = services
        };

        if (authenticatedUsername is not null)
        {
            http.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.Name, authenticatedUsername)],
                CookieAuthenticationDefaults.AuthenticationScheme));
        }

        return http;
    }

    private sealed class RecordingAuthenticationService : IAuthenticationService
    {
        public int SignInCalls { get; private set; }
        public int SignOutCalls { get; private set; }
        public ClaimsPrincipal? LastPrincipal { get; private set; }

        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
            Task.FromResult(AuthenticateResult.NoResult());

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
            Task.CompletedTask;

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
            Task.CompletedTask;

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties)
        {
            SignInCalls++;
            LastPrincipal = principal;
            return Task.CompletedTask;
        }

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
        {
            SignOutCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class AuthTestHost : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly TestDatabase _db;
        private readonly Uri _baseAddress;

        private AuthTestHost(WebApplication app, TestDatabase db, Uri baseAddress)
        {
            _app = app;
            _db = db;
            _baseAddress = baseAddress;
        }

        public static async Task<AuthTestHost> CreateAsync()
        {
            var testDb = new TestDatabase();
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");

            builder.Services.AddScoped(_ => testDb.CreateContext());
            builder.Services.AddSingleton<LoginThrottle>();
            builder.Services
                .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
                .AddCookie(AuthEndpoints.ConfigureCookieAuthentication);
            builder.Services.AddAuthorizationBuilder()
                .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
            builder.Services.AddRateLimiter(options =>
            {
                options.AddConcurrencyLimiter("password-check", limiter =>
                {
                    limiter.PermitLimit = 10;
                    limiter.QueueLimit = 20;
                });
            });

            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseRateLimiter();

            var api = app.MapGroup("/api");
            api.MapAuthEndpoints("password-check");
            api.MapGet("/documents", () => Results.Ok(Array.Empty<object>()));

            await app.StartAsync();
            var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
            return new AuthTestHost(app, testDb, new Uri(addresses.First()));
        }

        public HttpClient CreateClient() => new(new HttpClientHandler { UseCookies = false })
        {
            BaseAddress = _baseAddress
        };

        public AppDbContext CreateDbContext() => _db.CreateContext();

        public async Task SeedUserAsync(string username, string password, bool isActive)
        {
            using var db = _db.CreateContext();
            db.Users.Add(new AppUser
            {
                Username = username,
                PasswordHash = PasswordHasher.Hash(password),
                Role = UserRole.Admin,
                TeamId = "default",
                IsActive = isActive
            });
            await db.SaveChangesAsync();
        }

        public async Task SetUserActiveAsync(string username, bool isActive)
        {
            using var db = _db.CreateContext();
            var user = await db.Users.SingleAsync(u => u.Username == username);
            user.IsActive = isActive;
            await db.SaveChangesAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
            _db.Dispose();
        }
    }
}
