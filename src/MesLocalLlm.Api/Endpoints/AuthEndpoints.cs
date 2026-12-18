using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using MesLocalLlm.Core;
using MesLocalLlm.Core.DTOs;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Infrastructure.Data;
using MesLocalLlm.Infrastructure.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace MesLocalLlm.Api.Endpoints;

public static class AuthEndpoints
{
    public const string SecurityStampClaim = "mes:security-stamp";

    public static void ConfigureCookieAuthentication(CookieAuthenticationOptions options)
    {
        options.Cookie.Name = "mes.session";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
        // A password change gives the account a new stamp, and deactivation clears IsActive;
        // either one ends every existing session immediately.
        options.Events.OnValidatePrincipal = ValidatePrincipalAsync;
    }

    public static async Task ValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        var id = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        var stamp = context.Principal?.FindFirstValue(SecurityStampClaim);
        var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
        var valid = Guid.TryParse(id, out var userId) && stamp is not null &&
            await db.Users.AsNoTracking().AnyAsync(
                u => u.Id == userId && u.SecurityStamp == stamp && u.IsActive,
                context.HttpContext.RequestAborted);
        if (!valid)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }
    }

    public static void MapAuthEndpoints(this RouteGroupBuilder api, string passwordCheckLimit)
    {
        var auth = api.MapGroup("/auth").AllowAnonymous();

        // Only one person may create the first account, and only while there are no accounts.
        var setupLock = new SemaphoreSlim(1, 1);

        auth.MapGet("/status", async (HttpContext http, AppDbContext db, CancellationToken ct) =>
        {
            var setupRequired = !await db.Users.AnyAsync(ct);
            var signedIn = http.User.Identity?.IsAuthenticated == true;
            return Results.Ok(new { authenticated = signedIn, username = signedIn ? http.User.Identity!.Name : null, setupRequired });
        });

        auth.MapPost("/setup", async (Credentials req, HttpContext http, AppDbContext db, CancellationToken ct) =>
        {
            var problem = ValidateNewCredentials(req.Username, req.Password);
            if (problem is not null)
            {
                return Results.BadRequest(new { error = problem });
            }

            var trimmedUsername = req.Username.Trim();
            await setupLock.WaitAsync(ct);
            try
            {
                if (await db.Users.AnyAsync(ct))
                {
                    return Results.Conflict(new { error = "An account already exists. Sign in instead." });
                }

                db.Users.Add(new AppUser
                {
                    Username = trimmedUsername,
                    PasswordHash = PasswordHasher.Hash(req.Password),
                    Role = UserRole.Admin,
                    TeamId = "default",
                    IsActive = true
                });
                AddAudit(db, http, "AccountCreated", "Info", $"Created the first account '{trimmedUsername}'.", actor: trimmedUsername);
                await db.SaveChangesAsync(ct);
            }
            finally
            {
                setupLock.Release();
            }

            if (!await SignInAsync(http, db, trimmedUsername, ct))
            {
                return Results.Unauthorized();
            }

            return Results.Ok(new { authenticated = true, username = trimmedUsername, setupRequired = false });
        }).RequireRateLimiting(passwordCheckLimit);

        auth.MapPost("/login", HandleLoginAsync).RequireRateLimiting(passwordCheckLimit);

        auth.MapPost("/logout", async (HttpContext http, AppDbContext db, CancellationToken ct) =>
        {
            var actor = http.User.Identity?.Name;
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            if (actor is not null)
            {
                AddAudit(db, http, "Logout", "Info", $"'{actor}' signed out.", actor);
                await db.SaveChangesAsync(ct);
            }

            return Results.Ok(new { authenticated = false });
        });

        api.MapPost("/auth/password", HandleChangePasswordAsync).RequireRateLimiting(passwordCheckLimit);
    }

    public static async Task<IResult> HandleLoginAsync(
        Credentials req,
        HttpContext http,
        AppDbContext db,
        LoginThrottle throttle,
        CancellationToken ct)
    {
        var name = (req.Username ?? string.Empty).Trim();
        if (name.Length == 0 || name.Length > 64)
        {
            return Results.BadRequest(new { error = "Enter your user name and password." });
        }

        // The attempt counts from here, before the slow check, so parallel requests cannot all get past the limit.
        if (!throttle.TryBeginAttempt(name, ClientKey(http), out var remaining))
        {
            return Results.Json(
                new { error = $"Too many wrong passwords. Try again in {Math.Ceiling(remaining.TotalMinutes)} minute(s)." },
                statusCode: StatusCodes.Status429TooManyRequests);
        }

        // User names are ASCII only, so the invariant culture lowers them the same way as the database does.
        // The current culture would not: under Turkish, "ADMIN" lowers to "admın".
        var lowered = name.ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Username.ToLower() == lowered, ct);
        var passwordMatches = user is not null && PasswordHasher.Verify(req.Password ?? string.Empty, user.PasswordHash);
        if (user is null)
        {
            PasswordHasher.BurnTime();
        }

        if (!passwordMatches || !user!.IsActive)
        {
            AddAudit(db, http, "LoginFailed", "Warning", $"Failed sign-in for '{GovernanceRules.Truncate(name, 64)}'.", actor: null);
            await db.SaveChangesAsync(ct);
            return Results.Json(new { error = "Wrong user name or password." }, statusCode: StatusCodes.Status401Unauthorized);
        }

        if (!await SignInAsync(http, db, user.Username, ct))
        {
            AddAudit(db, http, "LoginFailed", "Warning", $"Failed sign-in for '{GovernanceRules.Truncate(name, 64)}'.", actor: null);
            await db.SaveChangesAsync(ct);
            return Results.Json(new { error = "Wrong user name or password." }, statusCode: StatusCodes.Status401Unauthorized);
        }

        throttle.RecordSuccess(name, ClientKey(http));
        AddAudit(db, http, "LoginSucceeded", "Info", $"'{user.Username}' signed in.", actor: user.Username);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { authenticated = true, username = user.Username, setupRequired = false });
    }

    public static async Task<IResult> HandleChangePasswordAsync(
        ChangePasswordRequest req,
        HttpContext http,
        AppDbContext db,
        LoginThrottle throttle,
        CancellationToken ct)
    {
        var name = http.User.Identity?.Name;
        var user = name is null
            ? null
            : await db.Users.FirstOrDefaultAsync(u => u.Username == name, ct);
        if (user is null || !user.IsActive)
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Unauthorized();
        }

        // Checked first, so a mistake in the new password does not use up an attempt.
        var problem = ValidateNewCredentials(user.Username, req.NewPassword ?? string.Empty);
        if (problem is not null)
        {
            return Results.BadRequest(new { error = problem });
        }

        if (!throttle.TryBeginAttempt(name!, ClientKey(http), out _))
        {
            return Results.Json(new { error = "Too many wrong passwords. Try again later." }, statusCode: StatusCodes.Status429TooManyRequests);
        }

        if (!PasswordHasher.Verify(req.CurrentPassword ?? string.Empty, user.PasswordHash))
        {
            return Results.BadRequest(new { error = "The current password is wrong." });
        }

        throttle.RecordSuccess(name!, ClientKey(http));
        user.PasswordHash = PasswordHasher.Hash(req.NewPassword!);
        // A new stamp ends every other session; this one gets a fresh cookie below.
        user.SecurityStamp = AppUser.NewSecurityStamp();
        AddAudit(db, http, "PasswordChanged", "Info", $"'{name}' changed the password. Other sessions were signed out.", name);
        await db.SaveChangesAsync(ct);

        if (!await SignInAsync(http, db, user.Username, ct))
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Unauthorized();
        }

        return Results.Ok(new { changed = true });
    }

    public static async Task<bool> SignInAsync(HttpContext http, AppDbContext db, string username, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Username == username, ct);
        if (user is null || !user.IsActive)
        {
            return false;
        }

        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Name, user.Username),
                new Claim(ClaimTypes.Role, user.Role.ToString()),
                new Claim(GovernanceEndpoints.TeamClaim, user.TeamId),
                new Claim(SecurityStampClaim, user.SecurityStamp)
            ],
            CookieAuthenticationDefaults.AuthenticationScheme);
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
        return true;
    }

    internal static string? ValidateNewCredentials(string? username, string? password)
    {
        username = username?.Trim() ?? string.Empty;
        if (!Regex.IsMatch(username, @"^[A-Za-z0-9._-]{3,64}$"))
        {
            return "The user name needs 3 to 64 letters, digits, dots, dashes or underscores.";
        }

        if (password is null || password.Length < 10 || password.Length > 128)
        {
            return "The password needs 10 to 128 characters.";
        }

        return password.Equals(username, StringComparison.OrdinalIgnoreCase)
            ? "The password must differ from the user name."
            : null;
    }

    // Wrong passwords are counted per user name and caller address, so a stranger cannot lock the owner out.
    private static string? ClientKey(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();

    private static void AddAudit(AppDbContext db, HttpContext http, string eventType, string severity, string message,
        string? actor, Guid? documentId = null, object? metadata = null)
    {
        db.AuditLogs.Add(new AuditLog
        {
            DocumentId = documentId,
            EventType = eventType,
            Severity = severity,
            Actor = actor,
            Message = GovernanceRules.Truncate(message, 1000)!,
            DataLeftNetwork = false,
            MetadataJson = JsonSerializer.Serialize(new { metadata, ip = http.Connection.RemoteIpAddress?.ToString() })
        });
    }
}
