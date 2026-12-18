using System.Security.Cryptography;
using System.Text.Json;
using MesLocalLlm.Core;
using MesLocalLlm.Core.DTOs;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Core.Scenarios;
using MesLocalLlm.Core.Security;
using MesLocalLlm.Infrastructure.Data;
using MesLocalLlm.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace MesLocalLlm.Api.Endpoints;

public static class CaseEndpoints
{
    public static void MapCaseEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/scenarios", (IScenarioRegistry registry) =>
        {
            var items = registry.GetActiveScenarios()
                .Select(s => new ScenarioSummaryDto(
                    s.Id,
                    s.Version,
                    s.Name,
                    s.Description,
                    s.ParsedMaxEgressPolicy.ToString(),
                    s.Roles.Select(r => new ScenarioRoleDto(r.Id, r.Label, r.MinCount, r.MaxCount, r.RepeatingRows)).ToList(),
                    s.Fields.Select(f => new ScenarioFieldDto(f.Key, f.Label, f.Role, f.DataType, f.Repeating, f.Required, f.ShowInTable)).ToList(),
                    s.Rules.Select(r => new ScenarioRuleSummaryDto(r.Id, r.Title, r.Operation)).ToList()))
                .ToList();

            return Results.Ok(items);
        });

        api.MapGet("/cases", async (
            HttpContext http,
            AppDbContext db,
            string? scenarioId,
            string? status,
            string? decision,
            int take = 50,
            int skip = 0,
            CancellationToken ct = default) =>
        {
            var actor = GovernanceEndpoints.GetActor(http);
            IQueryable<ReviewCase> query = db.Cases.AsNoTracking();
            if (actor.Role == UserRole.Specialist)
            {
                query = query.Where(c => c.TeamId == actor.TeamId);
            }

            if (!string.IsNullOrWhiteSpace(scenarioId))
            {
                query = query.Where(c => c.ScenarioId == scenarioId.Trim());
            }

            if (!string.IsNullOrWhiteSpace(status))
            {
                if (!Enum.TryParse<ProcessingStatus>(status, true, out var parsedStatus) || !Enum.IsDefined(parsedStatus))
                {
                    return Results.BadRequest(new { error = "Unknown processing status." });
                }

                query = query.Where(c => c.ProcessingStatus == parsedStatus);
            }

            if (!string.IsNullOrWhiteSpace(decision))
            {
                if (!Enum.TryParse<ReviewDecision>(decision, true, out var parsedDecision) || !Enum.IsDefined(parsedDecision))
                {
                    return Results.BadRequest(new { error = "Unknown review decision." });
                }

                query = query.Where(c => c.ReviewDecision == parsedDecision);
            }

            var items = await query
                .OrderByDescending(c => c.CreatedAtUtc)
                .ThenByDescending(c => c.Id)
                .Skip(Math.Max(skip, 0))
                .Take(Math.Clamp(take, 1, 200))
                .Select(c => new CaseListItemDto(
                    c.Id,
                    c.Title,
                    c.ScenarioId,
                    c.ScenarioVersion,
                    c.ProcessingStatus.ToString(),
                    c.EvaluationOutcome.ToString(),
                    c.ReviewDecision.ToString(),
                    c.Documents.Count,
                    c.RuleResults.Count(r => r.Outcome == RuleOutcome.Mismatch),
                    c.RuleResults.Count(r => r.Outcome == RuleOutcome.Unknown),
                    c.DataLeftNetwork,
                    c.CreatedAtUtc,
                    c.AnalyzedAtUtc))
                .ToListAsync(ct);

            return Results.Ok(items);
        });

        api.MapPost("/cases", async (
            CreateCaseRequest req,
            HttpContext http,
            IScenarioRegistry registry,
            AppDbContext db,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.ScenarioId))
            {
                return Results.BadRequest(new { error = "scenarioId is required." });
            }

            var scenario = registry.GetScenario(req.ScenarioId.Trim(), req.ScenarioVersion?.Trim());
            if (scenario is null)
            {
                return Results.BadRequest(new { error = $"Scenario '{req.ScenarioId}' is not active or does not exist." });
            }

            var actorCtx = GovernanceEndpoints.GetActor(http);
            if (actorCtx.Role == UserRole.Auditor)
            {
                return Results.Forbid();
            }

            var actor = actorCtx.Username;
            var title = string.IsNullOrWhiteSpace(req.Title)
                ? $"{scenario.Name} ({DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm})"
                : GovernanceRules.Truncate(req.Title.Trim(), 260)!;

            var reviewCase = new ReviewCase
            {
                Title = title,
                ScenarioId = scenario.Id,
                ScenarioVersion = scenario.Version,
                ProcessingStatus = ProcessingStatus.Queued,
                EvaluationOutcome = RuleOutcome.NotEvaluated,
                ReviewDecision = ReviewDecision.Pending,
                AppliedEgressPolicy = scenario.ParsedMaxEgressPolicy,
                DataLeftNetwork = false,
                TeamId = actorCtx.TeamId,
                CreatedBy = GovernanceRules.Truncate(actor, 64),
                CreatedAtUtc = DateTimeOffset.UtcNow
            };

            db.Cases.Add(reviewCase);
            db.AuditLogs.Add(new AuditLog
            {
                EventType = "CaseCreated",
                Severity = "Info",
                Actor = GovernanceRules.Truncate(actor, 64),
                Message = GovernanceRules.Truncate($"Created case '{reviewCase.Title}' for scenario '{scenario.Id}@{scenario.Version}'.", 1000)!,
                DataLeftNetwork = false,
                MetadataJson = JsonSerializer.Serialize(new { caseId = reviewCase.Id, scenarioId = scenario.Id, scenarioVersion = scenario.Version }),
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync(ct);

            var detail = await BuildCaseDetailAsync(db, reviewCase.Id, ct);
            return Results.Created($"/api/cases/{reviewCase.Id}", detail);
        });

        api.MapGet("/cases/{id:guid}", async (Guid id, HttpContext http, AppDbContext db, CancellationToken ct) =>
        {
            var actor = GovernanceEndpoints.GetActor(http);
            var teamId = await db.Cases.AsNoTracking().Where(c => c.Id == id).Select(c => c.TeamId).FirstOrDefaultAsync(ct);
            if (teamId is null)
            {
                return Results.NotFound();
            }

            if (!AccessControlRules.CanReadResource(actor, teamId))
            {
                return Results.Forbid();
            }

            var detail = await BuildCaseDetailAsync(db, id, ct);
            return detail is null ? Results.NotFound() : Results.Ok(detail);
        });

        api.MapPost("/cases/{id:guid}/documents", async (
            Guid id,
            HttpRequest request,
            HttpContext http,
            IScenarioRegistry registry,
            IPdfTextExtractor pdfExtractor,
            IOcrService ocr,
            IDocumentUploadRegistrationService registrationService,
            AppDbContext db,
            ILoggerFactory loggerFactory,
            CancellationToken ct) =>
        {
            var (actorCtx, authError) = await AuthorizeCaseWriteAsync(http, db, id, ct);
            if (authError is not null)
            {
                return authError;
            }

            var reviewCase = await db.Cases
                .Include(c => c.Documents)
                .FirstOrDefaultAsync(c => c.Id == id, ct);
            if (reviewCase is null)
            {
                return Results.NotFound(new { error = "Case not found." });
            }

            var scenario = registry.GetScenario(reviewCase.ScenarioId, reviewCase.ScenarioVersion);
            if (scenario is null)
            {
                return Results.Conflict(new { error = "Scenario definition for this case is no longer active." });
            }

            if (!request.HasFormContentType)
            {
                return Results.BadRequest(new { error = "Expected multipart/form-data with 'file' and 'role'." });
            }

            var form = await request.ReadFormAsync(ct);
            var role = form["role"].FirstOrDefault()?.Trim();
            var roleDef = scenario.Roles.FirstOrDefault(r => string.Equals(r.Id, role, StringComparison.OrdinalIgnoreCase));
            if (roleDef is null)
            {
                return Results.BadRequest(new { error = $"Unknown role '{role}' for scenario '{scenario.Id}'." });
            }

            var existingCount = reviewCase.Documents.Count(d => string.Equals(d.Role, roleDef.Id, StringComparison.OrdinalIgnoreCase));
            if (existingCount >= roleDef.MaxCount)
            {
                return Results.Conflict(new { error = $"Role '{roleDef.Label}' allows at most {roleDef.MaxCount} document(s)." });
            }

            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0)
            {
                return Results.BadRequest(new { error = "PDF file is required." });
            }

            if (!file.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new { error = "Only .pdf files are supported." });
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
                loggerFactory.CreateLogger("CaseEndpoints").LogWarning(ex, "Rejected unreadable PDF attachment.");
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
                        foreach (var (page, pageText) in read)
                        {
                            merged[page - 1] = pageText;
                        }

                        text = PdfExtractionResult.JoinPages(merged);
                        ocrPages = read.Count;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    loggerFactory.CreateLogger("CaseEndpoints").LogWarning(ex, "OCR failed for case attachment.");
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
                    TeamId: reviewCase.TeamId,
                    UploadedBy: actorCtx!.Username),
                ct);

            // A replayed Idempotency-Key returns an existing document. Never move it into this case's
            // team: a key reused across teams must not pull another team's document into the case.
            if (registration.IsIdempotentReplay &&
                !string.Equals(registration.Document.TeamId, reviewCase.TeamId, StringComparison.Ordinal))
            {
                return Results.Forbid();
            }

            var doc = await db.Documents.FirstAsync(d => d.Id == registration.Document.Id, ct);
            doc.ScenarioId = $"{scenario.Id}.{scenario.Version}";
            doc.Status = ProcessingStatus.Completed;
            doc.ProcessedAtUtc ??= DateTimeOffset.UtcNow;

            var caseDoc = new CaseDocument
            {
                CaseId = reviewCase.Id,
                DocumentId = doc.Id,
                Role = roleDef.Id,
                DisplayOrder = reviewCase.Documents.Count + 1,
                AttachedAtUtc = DateTimeOffset.UtcNow
            };
            db.CaseDocuments.Add(caseDoc);

            var actor = actorCtx.Username;
            db.AuditLogs.Add(new AuditLog
            {
                DocumentId = doc.Id,
                EventType = "CaseDocumentAttached",
                Severity = "Info",
                Actor = GovernanceRules.Truncate(actor, 64),
                Message = GovernanceRules.Truncate($"Attached '{doc.FileName}' as '{roleDef.Id}' to case '{reviewCase.Title}'.", 1000)!,
                DataLeftNetwork = false,
                MetadataJson = JsonSerializer.Serialize(new { caseId = reviewCase.Id, documentId = doc.Id, role = roleDef.Id }),
                CreatedAtUtc = DateTimeOffset.UtcNow
            });

            await db.SaveChangesAsync(ct);

            var detail = await BuildCaseDetailAsync(db, reviewCase.Id, ct);
            return Results.Created($"/api/cases/{reviewCase.Id}", detail);
        }).DisableAntiforgery();

        api.MapPost("/cases/{id:guid}/analyze", async (
            Guid id,
            HttpContext http,
            AppDbContext db,
            IDocumentWorkflow workflow,
            CancellationToken ct) =>
        {
            var (actorCtx, authError) = await AuthorizeCaseWriteAsync(http, db, id, ct);
            if (authError is not null)
            {
                return authError;
            }

            var hasDocs = await db.CaseDocuments.AsNoTracking().AnyAsync(cd => cd.CaseId == id, ct);
            if (!hasDocs)
            {
                return Results.BadRequest(new { error = "Attach at least one PDF document before starting analysis." });
            }

            await workflow.AnalyzeCaseAsync(id, actorCtx!.Username, CancellationToken.None);
            var detail = await BuildCaseDetailAsync(db, id, ct);
            return detail is null ? Results.NotFound() : Results.Ok(detail);
        });

        api.MapPatch("/cases/{id:guid}/fields/{evidenceId:guid}", async (
            Guid id,
            Guid evidenceId,
            UpdateFieldEvidenceRequest req,
            HttpContext http,
            AppDbContext db,
            IDocumentWorkflow workflow,
            CancellationToken ct) =>
        {
            var (actorCtx, authError) = await AuthorizeCaseWriteAsync(http, db, id, ct);
            if (authError is not null)
            {
                return authError;
            }

            if (string.IsNullOrWhiteSpace(req.Reason))
            {
                return Results.BadRequest(new { error = "A reason is required to correct an extracted field." });
            }

            var actor = actorCtx!.Username;
            try
            {
                await workflow.CorrectFieldAndReevaluateAsync(
                    id,
                    evidenceId,
                    req.RawValue,
                    req.Unit,
                    req.Currency,
                    actor,
                    req.Reason,
                    ct);
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }

            var detail = await BuildCaseDetailAsync(db, id, ct);
            return detail is null ? Results.NotFound() : Results.Ok(detail);
        });

        api.MapPost("/cases/{id:guid}/review", async (
            Guid id,
            CaseReviewRequest req,
            HttpContext http,
            AppDbContext db,
            CancellationToken ct) =>
        {
            // Role, then case existence and team, before any validation: nobody outside the team
            // learns anything about the case from a 400 or 409.
            var (authorizedActor, authError) = await AuthorizeCaseWriteAsync(http, db, id, ct);
            if (authError is not null)
            {
                return authError;
            }

            var actorCtx = authorizedActor!;
            if (!Enum.TryParse<ReviewDecision>(req.Decision, true, out var decision) || !Enum.IsDefined(decision))
            {
                return Results.BadRequest(new { error = "Decision must be Approved, Rejected or Pending." });
            }

            var note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim();
            if (note?.Length > 1000)
            {
                return Results.BadRequest(new { error = "The note is limited to 1000 characters." });
            }

            var reviewCase = await db.Cases.FirstOrDefaultAsync(c => c.Id == id, ct);
            if (reviewCase is null)
            {
                return Results.NotFound();
            }

            if (!AccessControlRules.CanWriteResource(actorCtx, reviewCase.TeamId))
            {
                return Results.Forbid();
            }

            if (reviewCase.ProcessingStatus != ProcessingStatus.Completed)
            {
                return Results.Conflict(new { error = "Only analyzed cases can be reviewed." });
            }

            if (decision == ReviewDecision.Rejected && note is null)
            {
                return Results.BadRequest(new { error = "Say why the case is rejected." });
            }

            if (decision == ReviewDecision.Approved &&
                note is null &&
                reviewCase.EvaluationOutcome is RuleOutcome.Mismatch or RuleOutcome.Unknown)
            {
                return Results.BadRequest(new { error = $"A written note is required to approve a case with '{reviewCase.EvaluationOutcome}' rule findings." });
            }

            var actor = actorCtx.Username;
            var previous = reviewCase.ReviewDecision;
            if (decision == ReviewDecision.Approved)
            {
                var approval = AccessControlRules.ApplyCaseApproval(reviewCase, actorCtx, note, DateTimeOffset.UtcNow);
                if (approval.Error is not null)
                {
                    return Results.Conflict(new { error = approval.Error });
                }

                if (approval.AwaitingSecondReviewer)
                {
                    db.AuditLogs.Add(new AuditLog
                    {
                        EventType = "CaseFirstApproved",
                        Severity = "Info",
                        Actor = GovernanceRules.Truncate(actor, 64),
                        Message = GovernanceRules.Truncate($"'{actor}' recorded first approval on case '{reviewCase.Title}'. Second reviewer required.", 1000)!,
                        DataLeftNetwork = false,
                        MetadataJson = JsonSerializer.Serialize(new { caseId = reviewCase.Id, firstApprovedBy = reviewCase.FirstApprovedBy, note }),
                        CreatedAtUtc = DateTimeOffset.UtcNow
                    });
                    await db.SaveChangesAsync(ct);
                    var pendingDetail = await BuildCaseDetailAsync(db, id, ct);
                    return Results.Ok(pendingDetail);
                }
            }
            else
            {
                reviewCase.ReviewDecision = decision;
                reviewCase.ReviewedBy = decision == ReviewDecision.Pending ? null : actor;
                reviewCase.ReviewedAtUtc = decision == ReviewDecision.Pending ? null : DateTimeOffset.UtcNow;
                reviewCase.ReviewNote = decision == ReviewDecision.Pending ? null : note;
                if (decision == ReviewDecision.Pending)
                {
                    reviewCase.FirstApprovedBy = null;
                    reviewCase.FirstApprovedAtUtc = null;
                    reviewCase.FirstApprovalNote = null;
                }
            }

            db.AuditLogs.Add(new AuditLog
            {
                EventType = "CaseReviewed",
                Severity = decision == ReviewDecision.Rejected ? "Warning" : "Info",
                Actor = GovernanceRules.Truncate(actor, 64),
                Message = GovernanceRules.Truncate($"'{actor}' set case '{reviewCase.Title}' to {decision} (was {previous}).", 1000)!,
                DataLeftNetwork = false,
                MetadataJson = JsonSerializer.Serialize(new { caseId = reviewCase.Id, previous = previous.ToString(), decision = decision.ToString(), note }),
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync(ct);

            var detail = await BuildCaseDetailAsync(db, id, ct);
            return Results.Ok(detail);
        });
    }

    private static async Task<(ActorContext? Actor, IResult? Error)> AuthorizeCaseWriteAsync(
        HttpContext http,
        AppDbContext db,
        Guid caseId,
        CancellationToken ct)
    {
        var actor = GovernanceEndpoints.GetActor(http);
        // Role first, as on the review endpoints: an Auditor must not learn whether a case exists.
        if (actor.Role is not (UserRole.Admin or UserRole.Specialist))
        {
            return (null, Results.Forbid());
        }

        var teamId = await db.Cases
            .AsNoTracking()
            .Where(c => c.Id == caseId)
            .Select(c => c.TeamId)
            .FirstOrDefaultAsync(ct);

        if (teamId is null)
        {
            return (null, Results.NotFound(new { error = "Case not found." }));
        }

        if (!AccessControlRules.CanWriteResource(actor, teamId))
        {
            return (null, Results.Forbid());
        }

        return (actor, null);
    }

    internal static async Task<CaseDetailDto?> BuildCaseDetailAsync(AppDbContext db, Guid id, CancellationToken ct)
    {
        var reviewCase = await db.Cases
            .AsNoTracking()
            .Where(c => c.Id == id)
            .Select(c => new
            {
                c.Id,
                c.Title,
                c.ScenarioId,
                c.ScenarioVersion,
                c.ProcessingStatus,
                c.EvaluationOutcome,
                c.ReviewDecision,
                c.ProcessingError,
                c.AppliedEgressPolicy,
                c.DataLeftNetwork,
                c.CreatedBy,
                c.ReviewedBy,
                c.ReviewedAtUtc,
                c.ReviewNote,
                c.CreatedAtUtc,
                c.AnalyzedAtUtc
            })
            .FirstOrDefaultAsync(ct);

        if (reviewCase is null)
        {
            return null;
        }

        var documents = await (
            from cd in db.CaseDocuments.AsNoTracking()
            where cd.CaseId == id
            orderby cd.DisplayOrder
            join doc in db.Documents.AsNoTracking() on cd.DocumentId equals doc.Id into docs
            from doc in docs.DefaultIfEmpty()
            select new CaseDocumentDto(
                cd.Id,
                cd.DocumentId,
                cd.Role,
                doc != null ? doc.FileName : "(missing)",
                doc != null ? doc.PageCount : 0,
                doc != null ? doc.OcrPages : 0,
                doc != null ? doc.UnreadPages : 0,
                db.DocumentFiles.Any(f => f.DocumentId == cd.DocumentId),
                cd.AttachedAtUtc))
            .ToListAsync(ct);

        var fieldEvidences = await db.CaseFieldEvidences
            .AsNoTracking()
            .Where(e => e.CaseId == id)
            .OrderBy(e => e.Role)
            .ThenBy(e => e.RowIndex ?? 0)
            .ThenBy(e => e.FieldKey)
            .Select(e => new CaseFieldEvidenceDto(
                e.Id,
                e.DocumentId,
                e.Role,
                e.FieldKey,
                e.RowIndex,
                e.RowKey,
                e.RawValue,
                e.NormalizedText,
                e.NormalizedNumber,
                e.Unit,
                e.Currency,
                e.PageNumber,
                e.Quote,
                e.FromOcr,
                e.IsOverridden,
                e.OriginalRawValue,
                e.OverriddenBy,
                e.OverriddenAtUtc,
                e.OverrideReason))
            .ToListAsync(ct);

        var rawRuleResults = await db.CaseRuleResults
            .AsNoTracking()
            .Where(r => r.CaseId == id)
            .OrderBy(r => r.RuleId)
            .ThenBy(r => r.RowIndex ?? 0)
            .Select(r => new
            {
                r.Id,
                r.RuleId,
                r.RuleTitle,
                r.ScenarioVersion,
                r.RowIndex,
                r.GroupKey,
                r.Outcome,
                r.Message,
                r.ExpectedValue,
                r.ActualValue,
                r.Difference,
                r.Unit,
                r.EvidenceIdsJson,
                r.EvaluatedAtUtc
            })
            .ToListAsync(ct);

        var ruleResults = rawRuleResults
            .Select(r => new CaseRuleResultDto(
                r.Id,
                r.RuleId,
                r.RuleTitle,
                r.ScenarioVersion,
                r.RowIndex,
                r.GroupKey,
                r.Outcome.ToString(),
                r.Message,
                r.ExpectedValue,
                r.ActualValue,
                r.Difference,
                r.Unit,
                ParseGuids(r.EvidenceIdsJson),
                r.EvaluatedAtUtc))
            .ToList();

        var fieldRevisions = (await db.CaseFieldRevisions
            .AsNoTracking()
            .Where(rev => rev.CaseId == id)
            .Select(rev => new CaseFieldRevisionDto(
                rev.Id,
                rev.FieldEvidenceId,
                rev.FieldKey,
                rev.RowIndex,
                rev.OldRawValue,
                rev.NewRawValue,
                rev.Actor,
                rev.Reason,
                rev.ScenarioVersion,
                rev.RevisedAtUtc))
            .ToListAsync(ct))
            .OrderByDescending(rev => rev.RevisedAtUtc)
            .ToList();

        return new CaseDetailDto(
            reviewCase.Id,
            reviewCase.Title,
            reviewCase.ScenarioId,
            reviewCase.ScenarioVersion,
            reviewCase.ProcessingStatus.ToString(),
            reviewCase.EvaluationOutcome.ToString(),
            reviewCase.ReviewDecision.ToString(),
            reviewCase.ProcessingError,
            reviewCase.AppliedEgressPolicy.ToString(),
            reviewCase.DataLeftNetwork,
            reviewCase.CreatedBy,
            reviewCase.ReviewedBy,
            reviewCase.ReviewedAtUtc,
            reviewCase.ReviewNote,
            reviewCase.CreatedAtUtc,
            reviewCase.AnalyzedAtUtc,
            documents,
            fieldEvidences,
            ruleResults,
            fieldRevisions);
    }

    private static IReadOnlyList<Guid> ParseGuids(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<Guid>>(json) ?? [];
        }
        catch
        {
            return [];
        }
    }
}
