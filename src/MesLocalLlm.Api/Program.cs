using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using MesLocalLlm.Agents;
using MesLocalLlm.Api.Endpoints;
using MesLocalLlm.Api.Workers;
using MesLocalLlm.Core;
using MesLocalLlm.Core.DTOs;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Core.Security;
using MesLocalLlm.Infrastructure;
using MesLocalLlm.Infrastructure.Data;
using MesLocalLlm.Infrastructure.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.RateLimiting;
using ContentDispositionHeaderValue = Microsoft.Net.Http.Headers.ContentDispositionHeaderValue;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddInsuranceAgents();
builder.Services.AddSingleton<LoginThrottle>();
builder.Services.AddHostedService<DocumentProcessingWorker>();

const string SecurityStampClaim = "mes:security-stamp";
const string PasswordCheckLimit = "password-check";

// The admin panel sends enums as names ("LocalOnly"); numbers are still accepted.
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// Only these pages may call the API from a browser.
string[] adminUiOrigins = ["http://localhost:5173", "http://localhost:3000"];

builder.Services.AddCors(options =>
{
    options.AddPolicy("AdminUi", policy =>
    {
        policy.WithOrigins(adminUiOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});

// The session lives in a cookie the page cannot read. The panel and the API share a site (localhost),
// so the cookie is sent even though their ports differ.
builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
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
        // A password change gives the account a new stamp, which ends every session signed in before it.
        options.Events.OnValidatePrincipal = async context =>
        {
            var id = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            var stamp = context.Principal?.FindFirstValue(SecurityStampClaim);
            var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
            var valid = Guid.TryParse(id, out var userId) && stamp is not null &&
                await db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.SecurityStamp == stamp, context.HttpContext.RequestAborted);
            if (!valid)
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            }
        };
    });

// Everything needs a signed-in user unless an endpoint says otherwise, so new endpoints are safe by default.
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

// Each password check takes a large share of a CPU core on purpose. Only a few run at once, so a
// flood of sign-in requests (with any user names) waits or is refused instead of stalling the server.
builder.Services.AddRateLimiter(options =>
{
    options.AddConcurrencyLimiter(PasswordCheckLimit, limiter =>
    {
        limiter.PermitLimit = 2;
        limiter.QueueLimit = 10;
        limiter.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
    });
    options.OnRejected = async (context, ct) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await context.HttpContext.Response.WriteAsJsonAsync(
            new { error = "Too many sign-in attempts at once. Try again in a moment." }, ct);
    };
});

var app = builder.Build();
var startup = new StartupState();
app.UseCors("AdminUi");

// CORS only hides responses; a foreign page could still submit a form. Refuse its writes outright.
// Callers without an Origin header (scripts, curl) are not browsers on someone else's site.
app.Use(async (context, next) =>
{
    var method = context.Request.Method;
    var origin = context.Request.Headers.Origin.ToString();
    if (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !HttpMethods.IsOptions(method)
        && origin.Length > 0 && !adminUiOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new { error = "Requests from this website are not allowed." });
        return;
    }

    await next();
});

// Until the database is created and upgraded, queries would fail on missing tables or columns.
// Say so plainly instead; health stays open so monitoring can see the state.
app.Use(async (context, next) =>
{
    if (!startup.DatabaseReady && !HttpMethods.IsOptions(context.Request.Method)
        && !context.Request.Path.StartsWithSegments("/api/health"))
    {
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await context.Response.WriteAsJsonAsync(new { error = "The database is not ready yet. Try again in a few seconds." });
        return;
    }

    await next();
});

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

// Create and upgrade the PostgreSQL schema. If the database is not up yet (Docker Compose often starts
// it after the API), keep trying in the background until it answers.
var startedAtUtc = DateTimeOffset.UtcNow;
if (!await TryPrepareDatabaseAsync(app, startedAtUtc, logFailure: true))
{
    _ = Task.Run(async () =>
    {
        var stopping = app.Lifetime.ApplicationStopping;
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), stopping);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (await TryPrepareDatabaseAsync(app, startedAtUtc, logFailure: false))
            {
                app.Logger.LogInformation("PostgreSQL answered; the schema is ready.");
                return;
            }
        }
    });
}

async Task<bool> TryPrepareDatabaseAsync(WebApplication host, DateTimeOffset startedAt, bool logFailure)
{
    using var scope = host.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    try
    {
        await db.Database.EnsureCreatedAsync();
        await SchemaUpgrade.ApplyAsync(db);
        // Create the settings row now so parallel first requests do not race to insert it.
        await scope.ServiceProvider.GetRequiredService<ISettingsService>().GetSettingsAsync();
        // Only mark orphaned non-queued documents as failed; documents with a persistent job in T1
        // will be reclaimed safely by DocumentProcessingWorker once their lease expires.
        var queuedDocIds = await db.ProcessingJobs
            .AsNoTracking()
            .Where(j => j.Status == JobStatus.Queued || j.Status == JobStatus.Claimed)
            .Select(j => j.DocumentId)
            .ToListAsync();
        await db.Documents
            .Where(d => (d.Status == ProcessingStatus.Queued || d.Status == ProcessingStatus.Processing)
                        && d.UploadedAtUtc < startedAt
                        && !queuedDocIds.Contains(d.Id))
            .ExecuteUpdateAsync(set => set
                .SetProperty(d => d.Status, ProcessingStatus.Failed)
                .SetProperty(d => d.Summary, "Processing was interrupted. Upload the document again."));
        startup.DatabaseReady = true;
        return true;
    }
    catch (Exception ex)
    {
        if (logFailure)
        {
            host.Logger.LogWarning(ex, "PostgreSQL is not reachable yet. Start Docker Compose (`docker compose up -d`). Retrying every 5 seconds.");
        }
        else
        {
            host.Logger.LogDebug(ex, "PostgreSQL is still not reachable.");
        }

        return false;
    }
}

var api = app.MapGroup("/api");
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

    await setupLock.WaitAsync(ct);
    try
    {
        if (await db.Users.AnyAsync(ct))
        {
            return Results.Conflict(new { error = "An account already exists. Sign in instead." });
        }

        db.Users.Add(new AppUser
        {
            Username = req.Username.Trim(),
            PasswordHash = PasswordHasher.Hash(req.Password),
            Role = UserRole.Admin,
            TeamId = "default",
            IsActive = true
        });
        AddAudit(db, http, "AccountCreated", "Info", $"Created the first account '{req.Username.Trim()}'.", actor: req.Username.Trim());
        await db.SaveChangesAsync(ct);
    }
    finally
    {
        setupLock.Release();
    }

    await SignInAsync(http, db, req.Username.Trim(), ct);
    return Results.Ok(new { authenticated = true, username = req.Username.Trim(), setupRequired = false });
}).RequireRateLimiting(PasswordCheckLimit);

auth.MapPost("/login", async (Credentials req, HttpContext http, AppDbContext db, LoginThrottle throttle, CancellationToken ct) =>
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
    var ok = user is not null && PasswordHasher.Verify(req.Password ?? string.Empty, user.PasswordHash);
    if (user is null)
    {
        PasswordHasher.BurnTime();
    }

    if (!ok)
    {
        AddAudit(db, http, "LoginFailed", "Warning", $"Failed sign-in for '{GovernanceRules.Truncate(name, 64)}'.", actor: null);
        await db.SaveChangesAsync(ct);
        return Results.Json(new { error = "Wrong user name or password." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    throttle.RecordSuccess(name, ClientKey(http));
    await SignInAsync(http, db, user!.Username, ct);
    AddAudit(db, http, "LoginSucceeded", "Info", $"'{user.Username}' signed in.", actor: user.Username);
    await db.SaveChangesAsync(ct);
    return Results.Ok(new { authenticated = true, username = user.Username, setupRequired = false });
}).RequireRateLimiting(PasswordCheckLimit);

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

api.MapPost("/auth/password", async (ChangePasswordRequest req, HttpContext http, AppDbContext db, LoginThrottle throttle, CancellationToken ct) =>
{
    var name = http.User.Identity!.Name!;
    var user = await db.Users.FirstOrDefaultAsync(u => u.Username == name, ct);
    if (user is null)
    {
        return Results.Unauthorized();
    }

    // Checked first, so a mistake in the new password does not use up an attempt.
    var problem = ValidateNewCredentials(user.Username, req.NewPassword ?? string.Empty);
    if (problem is not null)
    {
        return Results.BadRequest(new { error = problem });
    }

    if (!throttle.TryBeginAttempt(name, ClientKey(http), out _))
    {
        return Results.Json(new { error = "Too many wrong passwords. Try again later." }, statusCode: StatusCodes.Status429TooManyRequests);
    }

    if (!PasswordHasher.Verify(req.CurrentPassword ?? string.Empty, user.PasswordHash))
    {
        return Results.BadRequest(new { error = "The current password is wrong." });
    }

    throttle.RecordSuccess(name, ClientKey(http));
    user.PasswordHash = PasswordHasher.Hash(req.NewPassword!);
    // A new stamp ends every other session; this one gets a fresh cookie below.
    user.SecurityStamp = AppUser.NewSecurityStamp();
    AddAudit(db, http, "PasswordChanged", "Info", $"'{name}' changed the password. Other sessions were signed out.", name);
    await db.SaveChangesAsync(ct);
    await SignInAsync(http, db, user.Username, ct);
    return Results.Ok(new { changed = true });
}).RequireRateLimiting(PasswordCheckLimit);

// Left open for monitoring, so it says nothing beyond whether the database answers.
api.MapGet("/health", async (AppDbContext db, CancellationToken ct) =>
{
    var dbHealthy = await db.Database.CanConnectAsync(ct);
    return Results.Ok(new
    {
        status = dbHealthy ? "healthy" : "degraded",
        database = dbHealthy ? "connected" : "disconnected",
        timestampUtc = DateTimeOffset.UtcNow
    });
}).AllowAnonymous();

api.MapGet("/dashboard", async (HttpContext http, AppDbContext db, CancellationToken ct) =>
{
    var actor = GovernanceEndpoints.GetActor(http);
    IQueryable<InsuranceDocument> query = db.Documents.AsNoTracking();
    if (actor.Role == UserRole.Specialist)
    {
        query = query.Where(d => d.TeamId == actor.TeamId);
    }

    // T4: All aggregations execute in SQL without materializing document rows in memory.
    var summary = await DocumentQueries.GetDashboardSummaryAsync(query, ct);
    return Results.Ok(summary);
});

api.MapGet("/documents", async (
    HttpContext http,
    AppDbContext db,
    string? query,
    string? category,
    string? compliance,
    string? status,
    string? review,
    bool? awaitingReview,
    int take = 50,
    int skip = 0,
    CancellationToken ct = default) =>
{
    var actor = GovernanceEndpoints.GetActor(http);
    IQueryable<InsuranceDocument> docs = db.Documents.AsNoTracking();
    if (actor.Role == UserRole.Specialist)
    {
        docs = docs.Where(d => d.TeamId == actor.TeamId);
    }

    if (!string.IsNullOrWhiteSpace(query))
    {
        // Typed text is matched literally: % and _ are not wildcards for the person searching.
        var pattern = "%" + Regex.Replace(GovernanceRules.Truncate(query.Trim(), 100)!, @"[\\%_]", @"\$0") + "%";
        docs = docs.Where(d =>
            EF.Functions.ILike(d.FileName, pattern, "\\") ||
            (d.PolicyNumber != null && EF.Functions.ILike(d.PolicyNumber, pattern, "\\")) ||
            (d.ClaimNumber != null && EF.Functions.ILike(d.ClaimNumber, pattern, "\\")) ||
            (d.Summary != null && EF.Functions.ILike(d.Summary, pattern, "\\")) ||
            EF.Functions.ILike(d.ExtractedText, pattern, "\\"));
    }

    if (!string.IsNullOrWhiteSpace(category))
    {
        if (!Enum.TryParse<DocumentCategory>(category, true, out var parsed) || !Enum.IsDefined(parsed))
        {
            return Results.BadRequest(new { error = "Unknown category." });
        }

        docs = docs.Where(d => d.Category == parsed);
    }

    if (!string.IsNullOrWhiteSpace(compliance))
    {
        if (!Enum.TryParse<ComplianceStatus>(compliance, true, out var parsed) || !Enum.IsDefined(parsed))
        {
            return Results.BadRequest(new { error = "Unknown compliance status." });
        }

        docs = docs.Where(d => d.ComplianceStatus == parsed);
    }

    if (!string.IsNullOrWhiteSpace(status))
    {
        if (!Enum.TryParse<ProcessingStatus>(status, true, out var parsed) || !Enum.IsDefined(parsed))
        {
            return Results.BadRequest(new { error = "Unknown processing status." });
        }

        docs = docs.Where(d => d.Status == parsed);
    }

    if (awaitingReview is true)
    {
        docs = docs.WhereAwaitingReview();
    }
    else if (awaitingReview is false)
    {
        docs = docs.WhereNotAwaitingReview();
    }

    if (!string.IsNullOrWhiteSpace(review))
    {
        if (!Enum.TryParse<ReviewDecision>(review, true, out var parsed) || !Enum.IsDefined(parsed))
        {
            return Results.BadRequest(new { error = "Unknown review status." });
        }

        docs = docs.Where(d => d.ReviewDecision == parsed);
    }

    var total = await docs.CountAsync(ct);
    var items = await docs
        .OrderByDescending(d => d.UploadedAtUtc)
        .ThenByDescending(d => d.Id)
        .Skip(Math.Max(skip, 0))
        .Take(Math.Clamp(take, 1, 200))
        .Select(d => new DocumentListItemDto(
            d.Id,
            d.FileName,
            d.Category.ToString(),
            d.ClassificationConfidence,
            d.PolicyNumber,
            d.ClaimNumber,
            d.TotalAmountTry,
            d.ComplianceStatus.ToString(),
            d.RiskLevel.ToString(),
            d.Status.ToString(),
            d.DataLeftNetwork,
            d.PiiDetected,
            d.FrontierEscalationRecommended,
            d.FrontierEscalationExecuted,
            d.UploadedAtUtc,
            d.ProcessedAtUtc,
            d.DuplicateOfId != null,
            d.ReviewDecision.ToString(),
            d.ExternalCallState.ToString()))
        .ToListAsync(ct);

    return Results.Ok(new DocumentListPageDto(items, total));
});

api.MapGet("/documents/{id:guid}", async (Guid id, HttpContext http, AppDbContext db, CancellationToken ct) =>
{
    var actor = GovernanceEndpoints.GetActor(http);
    var doc = await db.Documents
        .AsNoTracking()
        .Include(d => d.AgentSteps.OrderBy(s => s.StepOrder))
        .FirstOrDefaultAsync(d => d.Id == id, ct);

    if (doc is null)
    {
        return Results.NotFound();
    }

    if (!AccessControlRules.CanReadResource(actor, doc.TeamId))
    {
        return Results.Forbid();
    }

    var hasFile = await db.DocumentFiles.AnyAsync(f => f.DocumentId == id, ct);
    var findings = ParseFindings(doc.FindingsJson);
    var preview = doc.ExtractedText.Length > 2000
        ? doc.ExtractedText[..2000] + "..."
        : doc.ExtractedText;

    var dto = new DocumentDetailDto(
        doc.Id,
        doc.FileName,
        doc.FileSizeBytes,
        doc.PageCount,
        doc.Category.ToString(),
        doc.ClassificationConfidence,
        doc.PolicyNumber,
        doc.ClaimNumber,
        doc.TotalAmountTry,
        doc.ComplianceStatus.ToString(),
        doc.RiskLevel.ToString(),
        doc.Status.ToString(),
        doc.Summary,
        findings,
        doc.AppliedEgressPolicy.ToString(),
        doc.DataLeftNetwork,
        doc.PiiDetected,
        doc.PiiRedactedCount,
        doc.FrontierEscalationRecommended,
        doc.FrontierEscalationExecuted,
        doc.FrontierAnalysisSummary,
        preview,
        doc.UploadedAtUtc,
        doc.ProcessedAtUtc,
        doc.AgentSteps.Select(s => new AgentStepLogDto(
            s.Id,
            s.StepOrder,
            s.AgentName,
            s.ExecutionTarget.ToString(),
            s.ModelName,
            s.DataLeftNetwork,
            s.DurationMs,
            s.Succeeded,
            s.ErrorMessage,
            s.OutputJson,
            s.ExecutedAtUtc,
            s.OutputValid,
            s.ValidationError)).ToList(),
        doc.ReviewDecision.ToString(),
        doc.ReviewedBy,
        doc.ReviewedAtUtc,
        doc.ReviewNote,
        doc.OcrPages,
        doc.UnreadPages,
        hasFile,
        DocumentChecks.WhyApprovalNeedsNote(doc.RiskLevel, doc.ComplianceStatus, doc.UnreadPages, doc.ExtractedText),
        doc.DuplicateOfId is not null,
        doc.DuplicateOfId,
        doc.DuplicateOfFileName,
        doc.DuplicateOfUploadedAtUtc,
        doc.ExternalCallState.ToString(),
        doc.ExternalCallRequestId);

    return Results.Ok(dto);
});

// The uploaded PDF, for comparing the AI's answer with the original.
api.MapGet("/documents/{id:guid}/file", async (Guid id, HttpContext http, AppDbContext db, CancellationToken ct) =>
{
    var file = await db.DocumentFiles.AsNoTracking().FirstOrDefaultAsync(f => f.DocumentId == id, ct);
    var name = await db.Documents.AsNoTracking().Where(d => d.Id == id).Select(d => d.FileName).FirstOrDefaultAsync(ct);
    if (file is null || name is null)
    {
        return Results.NotFound(new { error = "The original file is not stored. Documents uploaded before this feature have none." });
    }

    http.Response.Headers.XContentTypeOptions = "nosniff";
    // Only the admin panel may show it in a frame.
    http.Response.Headers.ContentSecurityPolicy = $"frame-ancestors {string.Join(' ', adminUiOrigins)}";
    // filename* carries the real (often Turkish) name as UTF-8; filename is an ASCII fallback.
    var disposition = new ContentDispositionHeaderValue("inline");
    disposition.SetHttpFileName(name);
    http.Response.Headers.ContentDisposition = disposition.ToString();
    return Results.File(file.Content, "application/pdf");
});

api.MapPost("/documents/{id:guid}/review", async (Guid id, ReviewRequest req, HttpContext http, AppDbContext db, CancellationToken ct) =>
{
    if (!Enum.TryParse<ReviewDecision>(req.Decision, true, out var decision) || !Enum.IsDefined(decision))
    {
        return Results.BadRequest(new { error = "Decision must be Approved, Rejected or Pending." });
    }

    var note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim();
    if (note?.Length > 1000)
    {
        return Results.BadRequest(new { error = "The note is limited to 1000 characters." });
    }

    var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == id, ct);
    if (doc is null)
    {
        return Results.NotFound();
    }

    if (doc.Status != ProcessingStatus.Completed)
    {
        return Results.Conflict(new { error = "Only documents that finished processing can be reviewed." });
    }

    if (decision == ReviewDecision.Rejected && note is null)
    {
        return Results.BadRequest(new { error = "Say why the document is rejected." });
    }

    var whyNoteNeeded = DocumentChecks.WhyApprovalNeedsNote(doc.RiskLevel, doc.ComplianceStatus, doc.UnreadPages, doc.ExtractedText);
    if (decision == ReviewDecision.Approved && note is null && whyNoteNeeded is not null)
    {
        return Results.BadRequest(new { error = $"Say why the document is approved: {whyNoteNeeded}." });
    }

    var actorCtx = GovernanceEndpoints.GetActor(http);
    if (!AccessControlRules.CanWriteResource(actorCtx, doc.TeamId))
    {
        return Results.Forbid();
    }

    var actor = actorCtx.Username;
    var previous = doc.ReviewDecision;
    if (decision == ReviewDecision.Approved)
    {
        var approval = AccessControlRules.ApplyDocumentApproval(doc, actorCtx, note, DateTimeOffset.UtcNow);
        if (approval.Error is not null)
        {
            return Results.Conflict(new { error = approval.Error });
        }

        if (approval.AwaitingSecondReviewer)
        {
            AddAudit(db, http, "DocumentFirstApproved", "Info",
                $"'{actor}' recorded first approval on high-risk '{doc.FileName}'. Second reviewer required.",
                actor, doc.Id, new { firstApprovedBy = doc.FirstApprovedBy, note });
            await db.SaveChangesAsync(ct);
            return Results.Ok(new
            {
                decision = doc.ReviewDecision.ToString(),
                awaitingSecondReviewer = true,
                firstApprovedBy = doc.FirstApprovedBy,
                firstApprovedAtUtc = doc.FirstApprovedAtUtc
            });
        }
    }
    else
    {
        doc.ReviewDecision = decision;
        doc.ReviewedBy = decision == ReviewDecision.Pending ? null : actor;
        doc.ReviewedAtUtc = decision == ReviewDecision.Pending ? null : DateTimeOffset.UtcNow;
        doc.ReviewNote = decision == ReviewDecision.Pending ? null : note;
        if (decision == ReviewDecision.Pending)
        {
            doc.FirstApprovedBy = null;
            doc.FirstApprovedAtUtc = null;
            doc.FirstApprovalNote = null;
        }
    }

    AddAudit(db, http, "DocumentReviewed", decision == ReviewDecision.Rejected ? "Warning" : "Info",
        $"'{actor}' set '{doc.FileName}' to {decision} (was {previous}).",
        actor, doc.Id, new { previous = previous.ToString(), decision = decision.ToString(), firstApprovedBy = doc.FirstApprovedBy, note });
    await db.SaveChangesAsync(ct);

    return Results.Ok(new
    {
        decision = doc.ReviewDecision.ToString(),
        reviewedBy = doc.ReviewedBy,
        reviewedAtUtc = doc.ReviewedAtUtc,
        reviewNote = doc.ReviewNote,
        firstApprovedBy = doc.FirstApprovedBy
    });
});

api.MapDelete("/documents/{id:guid}", async (
    Guid id,
    string? reason,
    HttpContext http,
    AppDbContext db,
    IDocumentDeletionService deletionService,
    CancellationToken ct) =>
{
    var actorCtx = GovernanceEndpoints.GetActor(http);
    var docMeta = await db.Documents
        .AsNoTracking()
        .Where(d => d.Id == id)
        .Select(d => new { d.TeamId, d.LegalHold })
        .FirstOrDefaultAsync(ct);

    if (docMeta is null)
    {
        return Results.NotFound();
    }

    if (!AccessControlRules.CanWriteResource(actorCtx, docMeta.TeamId))
    {
        return Results.Forbid();
    }

    if (docMeta.LegalHold)
    {
        return Results.Conflict(new { error = "This document is under legal hold and cannot be deleted." });
    }

    var outcome = await deletionService.DeleteAsync(
        id,
        actorCtx.Username,
        reason,
        http.Connection.RemoteIpAddress?.ToString(),
        ct);

    return outcome switch
    {
        DocumentDeleteOutcome.NotFound => Results.NotFound(),
        DocumentDeleteOutcome.InProgress => Results.Conflict(new { error = "The document is still being processed. Try again in a moment." }),
        _ => Results.Ok(new { deleted = true })
    };
});

api.MapPost("/documents/upload", async (
    HttpRequest request,
    IPdfTextExtractor pdfExtractor,
    IOcrService ocr,
    IDocumentUploadRegistrationService registrationService,
    IInsuranceAgentWorkflow workflow,
    CancellationToken ct) =>
{
    if (!request.HasFormContentType)
    {
        return Results.BadRequest(new { error = "Expected multipart/form-data with a PDF file." });
    }

    IFormCollection form;
    try
    {
        form = await request.ReadFormAsync(ct);
    }
    catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
    {
        return Results.Json(new { error = "The file is too large. The limit is 30 MB." }, statusCode: ex.StatusCode);
    }

    var file = form.Files.GetFile("file");
    if (file is null || file.Length == 0)
    {
        return Results.BadRequest(new { error = "PDF file is required." });
    }

    if (!file.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
    {
        return Results.BadRequest(new { error = "Only .pdf insurance documents are supported." });
    }

    var requestFrontier = bool.TryParse(form["requestFrontierEscalation"], out var rf) && rf;
    DataEgressPolicy? overridePolicy = null;
    string? policyText = form["egressPolicy"];
    if (!string.IsNullOrWhiteSpace(policyText))
    {
        if (!Enum.TryParse<DataEgressPolicy>(policyText, true, out var parsedPolicy) || !Enum.IsDefined(parsedPolicy))
        {
            return Results.BadRequest(new { error = "egressPolicy must be LocalOnly, RedactedFrontier or AllowFrontier." });
        }

        overridePolicy = parsedPolicy;
    }

    await using var ms = new MemoryStream();
    await file.CopyToAsync(ms, ct);
    var bytes = ms.ToArray();
    var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));

    ms.Position = 0;
    PdfExtractionResult extracted;
    try
    {
        extracted = pdfExtractor.Extract(ms);
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "Rejected unreadable PDF upload.");
        return Results.BadRequest(new { error = "The file could not be read as a PDF." });
    }

    // Pages with an image but no text of their own are scans. Read them with OCR when it is set up.
    // A page with neither is blank on purpose and is not counted as unread.
    var text = extracted.Text;
    var pages = extracted.PageTexts ?? [];
    var blankPages = extracted.ScannedPages();
    var ocrPages = 0;
    if (blankPages.Count > 0 && ocr.IsAvailable)
    {
        IReadOnlyDictionary<int, string> read;
        try
        {
            read = await ocr.RecognizeAsync(bytes, blankPages, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // OCR is an extra: without it the pages are counted as unread and the upload goes on.
            app.Logger.LogWarning(ex, "OCR failed; the scanned pages are left unread.");
            read = new Dictionary<int, string>();
        }

        if (read.Count > 0)
        {
            var merged = pages.ToList();
            foreach (var (page, pageText) in read)
            {
                merged[page - 1] = pageText;
            }

            text = PdfExtractionResult.JoinPages(merged);
            ocrPages = read.Count;
        }
    }

    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(idempotencyKey))
    {
        idempotencyKey = form["idempotencyKey"].FirstOrDefault();
    }
    if (idempotencyKey is not null && idempotencyKey.Trim().Length > 128)
    {
        return Results.BadRequest(new { error = "Idempotency-Key is limited to 128 characters." });
    }

    var registration = await registrationService.RegisterAsync(
        new DocumentUploadRegistrationRequest(
            FileName: Path.GetFileName(file.FileName),
            ContentType: file.ContentType ?? "application/pdf",
            FileSizeBytes: file.Length,
            Sha256Hash: sha256,
            ExtractedText: text,
            PageCount: extracted.PageCount,
            OcrPages: ocrPages,
            UnreadPages: blankPages.Count - ocrPages,
            PdfBytes: bytes,
            IdempotencyKey: idempotencyKey),
        ct);

    if (registration.IsIdempotentReplay)
    {
        var existing = registration.Document;
        return Results.Ok(new
        {
            existing.Id,
            existing.FileName,
            status = existing.Status.ToString(),
            summary = existing.Summary,
            category = existing.Category.ToString(),
            complianceStatus = existing.ComplianceStatus.ToString(),
            riskLevel = existing.RiskLevel.ToString(),
            existing.DataLeftNetwork,
            existing.FrontierEscalationExecuted,
            isDuplicate = existing.DuplicateOfId is not null,
            duplicateOfId = existing.DuplicateOfId,
            idempotentReplay = true
        });
    }

    // Once stored, finish the job even if the browser tab closes, so nothing stays in "Processing".
    var processed = await workflow.ProcessDocumentAsync(registration.Document, requestFrontier, overridePolicy, CancellationToken.None);
    return Results.Created($"/api/documents/{processed.Id}", new
    {
        processed.Id,
        processed.FileName,
        status = processed.Status.ToString(),
        summary = processed.Summary,
        category = processed.Category.ToString(),
        complianceStatus = processed.ComplianceStatus.ToString(),
        riskLevel = processed.RiskLevel.ToString(),
        processed.DataLeftNetwork,
        processed.FrontierEscalationExecuted,
        isDuplicate = processed.DuplicateOfId is not null,
        duplicateOfId = processed.DuplicateOfId,
        idempotentReplay = false
    });
}).DisableAntiforgery();

api.MapGet("/logs", async (AppDbContext db, int take = 100, CancellationToken ct = default) =>
{
    var limit = Math.Clamp(take, 1, 500);
    var logs = await db.AuditLogs
        .AsNoTracking()
        .OrderByDescending(l => l.CreatedAtUtc)
        .Take(limit)
        .Select(l => new AuditLogDto(
            l.Id,
            l.DocumentId,
            l.EventType,
            l.Severity,
            l.Actor,
            l.Message,
            l.DataLeftNetwork,
            l.MetadataJson,
            l.CreatedAtUtc))
        .ToListAsync(ct);

    return Results.Ok(logs);
});

api.MapGet("/settings", async (ISettingsService settingsService, CancellationToken ct) =>
{
    var s = await settingsService.GetSettingsAsync(ct);
    return Results.Ok(ToSettingsDto(s));
});

api.MapPut("/settings", async (
    UpdateSystemSettingsRequest req,
    HttpContext http,
    ISettingsService settingsService,
    AppDbContext db,
    IConfiguration configuration,
    CancellationToken ct) =>
{
    var actor = GovernanceEndpoints.GetActor(http);
    if (!AccessControlRules.CanManagePoliciesAndUsers(actor))
    {
        return Results.Forbid();
    }

    var allowedFrontierHosts = ReadFrontierAllowedHosts(configuration);
    var problem = ValidateSettings(req, allowedFrontierHosts);
    if (problem is not null)
    {
        return Results.BadRequest(new { error = problem });
    }

    var updated = await settingsService.UpdateSettingsAsync(new SystemSettings
    {
        LocalLlmEndpoint = req.LocalLlmEndpoint,
        LocalLlmModel = req.LocalLlmModel,
        FrontierEnabled = req.FrontierEnabled,
        FrontierEndpoint = req.FrontierEndpoint,
        FrontierModel = req.FrontierModel,
        FrontierApiKey = req.FrontierApiKey,
        DefaultEgressPolicy = req.DefaultEgressPolicy
    }, ct);

    AddAudit(db, http, "SettingsUpdated", "Info",
        $"Updated LLM governance settings. LocalModel={updated.LocalLlmModel}, DefaultPolicy={updated.DefaultEgressPolicy}, FrontierEnabled={updated.FrontierEnabled}.",
        http.User.Identity?.Name, null,
        new { updated.LocalLlmModel, updated.FrontierEnabled, policy = updated.DefaultEgressPolicy.ToString() });
    await db.SaveChangesAsync(ct);

    return Results.Ok(ToSettingsDto(updated));
});

api.MapCaseEndpoints();
api.MapGovernanceEndpoints();

app.Run();

static void AddAudit(AppDbContext db, HttpContext http, string eventType, string severity, string message,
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

// Wrong passwords are counted per user name and caller address, so a stranger cannot lock the owner out.
static string? ClientKey(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();

static async Task SignInAsync(HttpContext http, AppDbContext db, string username, CancellationToken ct)
{
    var user = await db.Users.AsNoTracking().FirstAsync(u => u.Username == username, ct);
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
}

static string? ValidateNewCredentials(string? username, string? password)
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

static SystemSettingsDto ToSettingsDto(SystemSettings s)
{
    var hasKey = !string.IsNullOrWhiteSpace(s.FrontierApiKey);
    var masked = hasKey && s.FrontierApiKey!.Length >= 8
        ? $"{s.FrontierApiKey[..4]}...{s.FrontierApiKey[^4..]}"
        : hasKey ? "****" : null;

    return new SystemSettingsDto(
        s.LocalLlmEndpoint,
        s.LocalLlmModel,
        s.FrontierEnabled,
        s.FrontierEndpoint,
        s.FrontierModel,
        hasKey,
        masked,
        s.DefaultEgressPolicy,
        s.UpdatedAtUtc);
}

static IReadOnlyList<string> ReadFrontierAllowedHosts(IConfiguration configuration)
{
    var section = configuration.GetSection("Llm:FrontierAllowedHosts");
    var items = section.GetChildren()
        .Select(c => c.Value?.Trim())
        .Where(v => !string.IsNullOrWhiteSpace(v))
        .Select(v => v!)
        .ToList();

    if (items.Count == 0 && !string.IsNullOrWhiteSpace(section.Value))
    {
        items.AddRange(section.Value
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    return items;
}

static string? ValidateSettings(UpdateSystemSettingsRequest req, IReadOnlyCollection<string>? allowedFrontierHosts = null)
{
    if (!GovernanceRules.IsLocalNetworkUrl(req.LocalLlmEndpoint) || req.LocalLlmEndpoint.Length > 300)
    {
        return "Local endpoint must be an http(s) address on this computer or your private network.";
    }

    if (!GovernanceRules.IsAllowedFrontierUrl(req.FrontierEndpoint, allowedFrontierHosts) || req.FrontierEndpoint.Length > 300)
    {
        return allowedFrontierHosts is { Count: > 0 }
            ? "Frontier endpoint must be a valid https:// address on an allowed host."
            : "Frontier endpoint must be a valid public https:// address.";
    }

    if (string.IsNullOrWhiteSpace(req.LocalLlmModel) || req.LocalLlmModel.Length > 120 ||
        string.IsNullOrWhiteSpace(req.FrontierModel) || req.FrontierModel.Length > 120)
    {
        return "Model names are required and limited to 120 characters.";
    }

    if (req.FrontierApiKey?.Length > 500)
    {
        return "The API key is limited to 500 characters.";
    }

    return Enum.IsDefined(req.DefaultEgressPolicy) ? null : "Unknown data egress policy.";
}

static IReadOnlyList<string> ParseFindings(string findingsJson)
{
    try
    {
        return JsonSerializer.Deserialize<List<string>>(findingsJson) ?? [];
    }
    catch
    {
        return [];
    }
}

/// <summary>Set once the database schema is created and upgraded; requests wait for it.</summary>
sealed class StartupState
{
    public volatile bool DatabaseReady;
}
