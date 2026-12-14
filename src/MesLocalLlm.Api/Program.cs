using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using MesLocalLlm.Agents;
using MesLocalLlm.Core;
using MesLocalLlm.Core.DTOs;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Infrastructure;
using MesLocalLlm.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddInsuranceAgents();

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
            .AllowAnyMethod();
    });
});

var app = builder.Build();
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

// Ensure PostgreSQL schema exists on startup for frictionless local / Docker demo
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    try
    {
        await db.Database.EnsureCreatedAsync();
        // Create the settings row now so parallel first requests do not race to insert it.
        await scope.ServiceProvider.GetRequiredService<ISettingsService>().GetSettingsAsync();
        // Nothing resumes a half-processed document after a restart, so say so.
        await db.Documents
            .Where(d => d.Status == ProcessingStatus.Queued || d.Status == ProcessingStatus.Processing)
            .ExecuteUpdateAsync(set => set
                .SetProperty(d => d.Status, ProcessingStatus.Failed)
                .SetProperty(d => d.Summary, "Processing was interrupted. Upload the document again."));
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "PostgreSQL is not reachable yet. Start Docker Compose (`docker compose up -d`).");
    }
}

var api = app.MapGroup("/api");

api.MapGet("/health", async (AppDbContext db, ISettingsService settingsService, CancellationToken ct) =>
{
    var dbHealthy = await db.Database.CanConnectAsync(ct);
    var settings = dbHealthy ? await settingsService.GetSettingsAsync(ct) : null;
    return Results.Ok(new
    {
        status = dbHealthy ? "healthy" : "degraded",
        database = dbHealthy ? "connected" : "disconnected",
        localModel = settings?.LocalLlmModel ?? "mesguard-insurance-lora",
        defaultEgressPolicy = settings?.DefaultEgressPolicy.ToString() ?? "LocalOnly",
        timestampUtc = DateTimeOffset.UtcNow
    });
});

api.MapGet("/dashboard", async (AppDbContext db, CancellationToken ct) =>
{
    var docs = await db.Documents.AsNoTracking().ToListAsync(ct);
    var total = docs.Count;
    var localOnly = docs.Count(d => !d.DataLeftNetwork);
    var frontierEscalated = docs.Count(d => d.DataLeftNetwork);
    var compliant = docs.Count(d => d.ComplianceStatus == ComplianceStatus.Compliant);
    var flagged = docs.Count(d => d.ComplianceStatus is ComplianceStatus.NeedsReview or ComplianceStatus.NonCompliant);
    var zeroEgressPct = total == 0 ? 100.0 : Math.Round((double)localOnly / total * 100.0, 1);

    var breakdown = docs
        .GroupBy(d => d.Category.ToString())
        .ToDictionary(g => g.Key, g => g.Count());

    return Results.Ok(new DashboardSummaryDto(
        total,
        localOnly,
        frontierEscalated,
        compliant,
        flagged,
        zeroEgressPct,
        breakdown));
});

api.MapGet("/documents", async (AppDbContext db, CancellationToken ct) =>
{
    var items = await db.Documents
        .AsNoTracking()
        .OrderByDescending(d => d.UploadedAtUtc)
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
            db.Documents.Any(o => o.Sha256Hash == d.Sha256Hash && o.UploadedAtUtc < d.UploadedAtUtc && o.Status != ProcessingStatus.Failed)))
        .ToListAsync(ct);

    return Results.Ok(items);
});

api.MapGet("/documents/{id:guid}", async (Guid id, AppDbContext db, CancellationToken ct) =>
{
    var doc = await db.Documents
        .AsNoTracking()
        .Include(d => d.AgentSteps.OrderBy(s => s.StepOrder))
        .FirstOrDefaultAsync(d => d.Id == id, ct);

    if (doc is null)
    {
        return Results.NotFound();
    }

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
            s.ExecutedAtUtc)).ToList());

    return Results.Ok(dto);
});

api.MapPost("/documents/upload", async (
    HttpRequest request,
    IPdfTextExtractor pdfExtractor,
    AppDbContext db,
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

    var doc = new InsuranceDocument
    {
        FileName = GovernanceRules.TruncateFileName(Path.GetFileName(file.FileName), 260),
        ContentType = GovernanceRules.Truncate(file.ContentType, 120) ?? "application/pdf",
        FileSizeBytes = file.Length,
        Sha256Hash = sha256,
        ExtractedText = extracted.Text,
        PageCount = extracted.PageCount,
        Status = ProcessingStatus.Queued,
        UploadedAtUtc = DateTimeOffset.UtcNow
    };

    db.Documents.Add(doc);
    await db.SaveChangesAsync(ct);

    // Once stored, finish the job even if the browser tab closes, so nothing stays in "Processing".
    var processed = await workflow.ProcessDocumentAsync(doc, requestFrontier, overridePolicy, CancellationToken.None);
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
        processed.FrontierEscalationExecuted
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
    ISettingsService settingsService,
    AppDbContext db,
    CancellationToken ct) =>
{
    var problem = ValidateSettings(req);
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

    db.AuditLogs.Add(new AuditLog
    {
        EventType = "SettingsUpdated",
        Severity = "Info",
        Message = $"Updated LLM governance settings. LocalModel={updated.LocalLlmModel}, DefaultPolicy={updated.DefaultEgressPolicy}, FrontierEnabled={updated.FrontierEnabled}.",
        DataLeftNetwork = false,
        MetadataJson = JsonSerializer.Serialize(new
        {
            updated.LocalLlmModel,
            updated.FrontierEnabled,
            policy = updated.DefaultEgressPolicy.ToString()
        })
    });
    await db.SaveChangesAsync(ct);

    return Results.Ok(ToSettingsDto(updated));
});

app.Run();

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

static string? ValidateSettings(UpdateSystemSettingsRequest req)
{
    if (!GovernanceRules.IsLocalNetworkUrl(req.LocalLlmEndpoint) || req.LocalLlmEndpoint.Length > 300)
    {
        return "Local endpoint must be an http(s) address on this computer or your private network.";
    }

    if (!GovernanceRules.IsHttpUrl(req.FrontierEndpoint) || req.FrontierEndpoint.Length > 300)
    {
        return "Frontier endpoint must be a valid http(s) address.";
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
