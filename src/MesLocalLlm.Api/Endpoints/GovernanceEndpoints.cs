using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using MesLocalLlm.Core;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Core.Security;
using MesLocalLlm.Infrastructure.Data;
using MesLocalLlm.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace MesLocalLlm.Api.Endpoints;

public sealed record CreateUserRequest(string Username, string Password, string Role, string? TeamId);
public sealed record LegalHoldRequest(bool Hold, string? Reason);
public sealed record RetentionRunRequest(bool DryRun = true);
public sealed record FrontierApprovalRequest(string ContentDigest, string PolicyVersion, string? EgressPolicy = null);
public sealed record UpdateRetentionPolicyRequest(
    int PdfRetentionDays,
    int ExtractedTextRetentionDays,
    int AgentOutputRetentionDays,
    int AuditLogRetentionDays,
    int BackupRetentionDays);

public static class GovernanceEndpoints
{
    public const string TeamClaim = "mes:team";

    public static ActorContext GetActor(HttpContext http)
    {
        var name = http.User.Identity?.Name ?? "anonymous";
        var roleRaw = http.User.FindFirstValue(ClaimTypes.Role);
        var role = Enum.TryParse<UserRole>(roleRaw, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : UserRole.Specialist;
        var team = http.User.FindFirstValue(TeamClaim);
        if (string.IsNullOrWhiteSpace(team))
        {
            team = "default";
        }
        return new ActorContext(name, role, team);
    }

    public static void MapGovernanceEndpoints(this RouteGroupBuilder api)
    {
        // G1: Personal Account Management (Admin only)
        api.MapGet("/users", async (HttpContext http, AppDbContext db, CancellationToken ct) =>
        {
            var actor = GetActor(http);
            if (!AccessControlRules.CanManagePoliciesAndUsers(actor))
            {
                return Results.Forbid();
            }

            var users = await db.Users
                .AsNoTracking()
                .OrderBy(u => u.Username)
                .Select(u => new
                {
                    u.Id,
                    u.Username,
                    role = u.Role.ToString(),
                    u.TeamId,
                    u.IsActive,
                    u.CreatedAtUtc
                })
                .ToListAsync(ct);

            return Results.Ok(users);
        });

        api.MapPost("/users", async (CreateUserRequest req, HttpContext http, AppDbContext db, CancellationToken ct) =>
        {
            var actor = GetActor(http);
            if (!AccessControlRules.CanManagePoliciesAndUsers(actor))
            {
                return Results.Forbid();
            }

            var username = (req.Username ?? string.Empty).Trim();
            if (username.Length is < 3 or > 64 || (req.Password ?? string.Empty).Length < 10)
            {
                return Results.BadRequest(new { error = "Username must be 3-64 characters and password at least 10 characters." });
            }

            if (!Enum.TryParse<UserRole>(req.Role, true, out var role) || !Enum.IsDefined(role))
            {
                return Results.BadRequest(new { error = "Role must be Specialist, Admin, or Auditor." });
            }

            var teamId = string.IsNullOrWhiteSpace(req.TeamId) ? "default" : GovernanceRules.Truncate(req.TeamId.Trim(), 64)!;
            var lowered = username.ToLowerInvariant();
            if (await db.Users.AnyAsync(u => u.Username.ToLower() == lowered, ct))
            {
                return Results.Conflict(new { error = $"User '{username}' already exists." });
            }

            var user = new AppUser
            {
                Username = username,
                PasswordHash = PasswordHasher.Hash(req.Password!),
                Role = role,
                TeamId = teamId,
                IsActive = true
            };
            db.Users.Add(user);
            db.AuditLogs.Add(new AuditLog
            {
                EventType = "UserCreated",
                Severity = "Info",
                Actor = actor.Username,
                Message = $"'{actor.Username}' created account '{username}' (Role={role}, Team={teamId}).",
                DataLeftNetwork = false,
                MetadataJson = JsonSerializer.Serialize(new { user.Id, username, role = role.ToString(), teamId }),
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync(ct);

            return Results.Created($"/api/users/{user.Id}", new
            {
                user.Id,
                user.Username,
                role = user.Role.ToString(),
                user.TeamId,
                user.IsActive,
                user.CreatedAtUtc
            });
        });

        // G3: Retention Schedules, Dry-Run Preview, Legal Hold & Tombstone Replay
        api.MapGet("/retention/policy", async (HttpContext http, IRetentionService retention, CancellationToken ct) =>
        {
            var actor = GetActor(http);
            if (!AccessControlRules.CanReadAuditLogs(actor))
            {
                return Results.Forbid();
            }

            return Results.Ok(await retention.GetPolicyAsync(ct));
        });

        api.MapPut("/retention/policy", async (
            UpdateRetentionPolicyRequest req,
            HttpContext http,
            IRetentionService retention,
            CancellationToken ct) =>
        {
            var actor = GetActor(http);
            if (!AccessControlRules.CanManagePoliciesAndUsers(actor))
            {
                return Results.Forbid();
            }

            try
            {
                var updated = await retention.UpdatePolicyAsync(new RetentionPolicy
                {
                    PdfRetentionDays = req.PdfRetentionDays,
                    ExtractedTextRetentionDays = req.ExtractedTextRetentionDays,
                    AgentOutputRetentionDays = req.AgentOutputRetentionDays,
                    AuditLogRetentionDays = req.AuditLogRetentionDays,
                    BackupRetentionDays = req.BackupRetentionDays
                }, actor.Username, ct);

                return Results.Ok(updated);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapGet("/retention/preview", async (HttpContext http, IRetentionService retention, CancellationToken ct) =>
        {
            var actor = GetActor(http);
            if (!AccessControlRules.CanReadAuditLogs(actor))
            {
                return Results.Forbid();
            }

            return Results.Ok(await retention.RunAsync(actor.Username, dryRun: true, cancellationToken: ct));
        });

        api.MapPost("/retention/run", async (
            RetentionRunRequest req,
            HttpContext http,
            IRetentionService retention,
            CancellationToken ct) =>
        {
            var actor = GetActor(http);
            if (!AccessControlRules.CanManagePoliciesAndUsers(actor))
            {
                return Results.Forbid();
            }

            return Results.Ok(await retention.RunAsync(actor.Username, req.DryRun, cancellationToken: ct));
        });

        api.MapPost("/retention/replay-tombstones", async (HttpContext http, IRetentionService retention, CancellationToken ct) =>
        {
            var actor = GetActor(http);
            if (!AccessControlRules.CanManagePoliciesAndUsers(actor))
            {
                return Results.Forbid();
            }

            return Results.Ok(await retention.ReplayTombstonesAsync(actor.Username, ct));
        });

        api.MapPost("/documents/{id:guid}/legal-hold", async (
            Guid id,
            LegalHoldRequest req,
            HttpContext http,
            IRetentionService retention,
            CancellationToken ct) =>
        {
            var actor = GetActor(http);
            if (!AccessControlRules.CanManagePoliciesAndUsers(actor))
            {
                return Results.Forbid();
            }

            var updated = await retention.SetLegalHoldAsync(id, req.Hold, req.Reason, actor.Username, ct);
            return updated ? Results.Ok(new { documentId = id, legalHold = req.Hold }) : Results.NotFound();
        });

        // T1: Async 202 Accepted Persistent Upload Queue + Job Status Endpoint
        api.MapPost("/documents/enqueue", async (
            HttpRequest request,
            HttpContext http,
            IPdfTextExtractor pdfExtractor,
            IOcrService ocr,
            IDocumentUploadRegistrationService registrationService,
            IDocumentJobQueueService jobQueue,
            AppDbContext db,
            CancellationToken ct) =>
        {
            var actor = GetActor(http);
            if (actor.Role == UserRole.Auditor)
            {
                return Results.Forbid();
            }

            if (!request.HasFormContentType)
            {
                return Results.BadRequest(new { error = "Expected multipart/form-data with a PDF file." });
            }

            var form = await request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0 || !file.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new { error = "A valid .pdf file is required." });
            }

            // G2: Upload-time Frontier escalation is ignored; external dispatch requires explicit preview and approval via /api/documents/{id}/frontier-escalate.
            DataEgressPolicy? overridePolicy = null;
            string? policyText = form["egressPolicy"];
            if (!string.IsNullOrWhiteSpace(policyText))
            {
                if (!Enum.TryParse<DataEgressPolicy>(policyText, true, out var parsed) || !Enum.IsDefined(parsed))
                {
                    return Results.BadRequest(new { error = "Invalid egressPolicy." });
                }
                overridePolicy = parsed;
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
            catch
            {
                return Results.BadRequest(new { error = "The file could not be read as a PDF." });
            }

            var text = extracted.Text;
            var pages = extracted.PageTexts ?? [];
            var blankPages = extracted.ScannedPages();
            var ocrPages = 0;
            if (blankPages.Count > 0 && ocr.IsAvailable)
            {
                try
                {
                    var read = await ocr.RecognizeAsync(bytes, blankPages, ct);
                    if (read.Count > 0)
                    {
                        var merged = pages.ToList();
                        foreach (var (page, pageText) in read) merged[page - 1] = pageText;
                        text = PdfExtractionResult.JoinPages(merged);
                        ocrPages = read.Count;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                }
            }

            var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault();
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
                    IdempotencyKey: idempotencyKey,
                    TeamId: actor.TeamId,
                    UploadedBy: actor.Username),
                ct);

            var doc = registration.Document;
            if (!registration.IsIdempotentReplay)
            {
                var job = await jobQueue.EnqueueAsync(doc.Id, requestFrontierEscalation: false, overridePolicy, ct);
                return Results.Accepted($"/api/jobs/{job.Id}", new
                {
                    jobId = job.Id,
                    documentId = doc.Id,
                    status = job.Status.ToString(),
                    stage = job.Stage
                });
            }

            if (!AccessControlRules.CanReadResource(actor, doc.TeamId))
            {
                return Results.Forbid();
            }

            var existingJob = await db.ProcessingJobs
                .AsNoTracking()
                .Where(j => j.DocumentId == doc.Id)
                .OrderByDescending(j => j.CreatedAtUtc)
                .FirstOrDefaultAsync(ct);

            return Results.Accepted(
                existingJob is not null ? $"/api/jobs/{existingJob.Id}" : $"/api/documents/{doc.Id}",
                new
                {
                    jobId = existingJob?.Id,
                    documentId = doc.Id,
                    status = existingJob?.Status.ToString() ?? doc.Status.ToString(),
                    stage = existingJob?.Stage ?? doc.Status.ToString(),
                    idempotentReplay = true
                });
        }).DisableAntiforgery();

        api.MapGet("/jobs/{jobId:guid}", async (Guid jobId, HttpContext http, AppDbContext db, CancellationToken ct) =>
        {
            var actor = GetActor(http);
            var job = await db.ProcessingJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == jobId, ct);
            if (job is null)
            {
                return Results.NotFound();
            }

            var teamId = await db.Documents
                .AsNoTracking()
                .Where(d => d.Id == job.DocumentId)
                .Select(d => d.TeamId)
                .FirstOrDefaultAsync(ct);

            if (teamId is not null && !AccessControlRules.CanReadResource(actor, teamId))
            {
                return Results.Forbid();
            }

            return Results.Ok(new
            {
                job.Id,
                job.DocumentId,
                status = job.Status.ToString(),
                job.Stage,
                job.AttemptCount,
                job.MaxAttempts,
                job.FrontierCallDispatched,
                job.LastError,
                job.CreatedAtUtc,
                job.CompletedAtUtc
            });
        });

        // G2: Preview egress payload (RedactedFrontier allowlisted package or AllowFrontier raw text) with content digest & policy version
        api.MapGet("/documents/{id:guid}/frontier-preview", async (
            Guid id,
            string? egressPolicy,
            HttpContext http,
            AppDbContext db,
            ISettingsService settingsService,
            CancellationToken ct) =>
        {
            var actor = GetActor(http);
            var doc = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
            if (doc is null) return Results.NotFound();
            if (!AccessControlRules.CanReadResource(actor, doc.TeamId)) return Results.Forbid();

            DataEgressPolicy? requestedPolicy = null;
            if (!string.IsNullOrWhiteSpace(egressPolicy))
            {
                if (!Enum.TryParse<DataEgressPolicy>(egressPolicy, true, out var parsed) || !Enum.IsDefined(parsed))
                {
                    return Results.BadRequest(new { error = "egressPolicy must be LocalOnly, RedactedFrontier or AllowFrontier." });
                }
                requestedPolicy = parsed;
            }

            var settings = await settingsService.GetSettingsAsync(ct);
            var preview = FrontierEgressGovernance.BuildPreview(doc, settings, requestedPolicy);

            return Results.Ok(new
            {
                preview.Package,
                preview.RawText,
                preview.ContentDigest,
                preview.PolicyVersion,
                effectivePolicy = preview.EffectivePolicy.ToString(),
                allowed = preview.EffectivePolicy != DataEgressPolicy.LocalOnly && settings.FrontierEnabled && !string.IsNullOrWhiteSpace(settings.FrontierApiKey)
            });
        });

        // G2 + G4: Verify user's digest & policy-version bound approval and dispatch through the single approved workflow chokepoint
        api.MapPost("/documents/{id:guid}/frontier-escalate", async (
            Guid id,
            FrontierApprovalRequest req,
            HttpContext http,
            AppDbContext db,
            IInsuranceAgentWorkflow workflow,
            CancellationToken ct) =>
        {
            var actor = GetActor(http);
            var doc = await db.Documents.Include(d => d.AgentSteps).FirstOrDefaultAsync(d => d.Id == id, ct);
            if (doc is null) return Results.NotFound();
            if (!AccessControlRules.CanWriteResource(actor, doc.TeamId)) return Results.Forbid();
            // Only a document whose local processing has finished may go out: a queued or running one
            // can still change, and a failed one has no local result to compare against.
            if (doc.Status != ProcessingStatus.Completed)
            {
                return Results.Conflict(new { error = "Only documents whose local processing has completed can be sent to the Frontier model." });
            }

            DataEgressPolicy? requestedPolicy = null;
            if (!string.IsNullOrWhiteSpace(req.EgressPolicy))
            {
                if (!Enum.TryParse<DataEgressPolicy>(req.EgressPolicy, true, out var parsed) || !Enum.IsDefined(parsed))
                {
                    return Results.BadRequest(new { error = "egressPolicy must be LocalOnly, RedactedFrontier or AllowFrontier." });
                }
                requestedPolicy = parsed;
            }

            var token = new FrontierApprovalToken(req.ContentDigest, req.PolicyVersion, actor.Username, DateTimeOffset.UtcNow);
            var result = await workflow.ExecuteApprovedFrontierEscalationAsync(doc, token, requestedPolicy, ct);

            if (!result.Approved)
            {
                return Results.Conflict(new
                {
                    error = result.DenialReason,
                    currentDigest = result.Preview.ContentDigest,
                    currentPolicyVersion = result.Preview.PolicyVersion
                });
            }

            return Results.Ok(new
            {
                approved = true,
                result.Preview.ContentDigest,
                result.Preview.PolicyVersion,
                effectivePolicy = result.Preview.EffectivePolicy.ToString(),
                result.Preview.Package,
                externalCallState = result.Document.ExternalCallState.ToString(),
                externalCallRequestId = result.Document.ExternalCallRequestId,
                frontierEscalationExecuted = result.Document.FrontierEscalationExecuted,
                frontierAnalysisSummary = result.Document.FrontierAnalysisSummary,
                dataLeftNetwork = result.Document.DataLeftNetwork
            });
        });
    }
}
