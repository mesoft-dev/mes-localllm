using MesLocalLlm.Agents.Clients;
using MesLocalLlm.Agents.Workflows;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Core.Scenarios;
using MesLocalLlm.Infrastructure.Scenarios;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace MesLocalLlm.Tests;

/// <summary>
/// Ü1–Ü4 + S1 (Insurance Claim Comparison) &amp; S2 (Manufacturing QC Report) end-to-end acceptance tests,
/// plus legacy InsuranceDocument compatibility verification.
/// </summary>
public sealed class ScenarioRuleEngineTests
{
    private static FileSystemScenarioRegistry LoadRepoRegistry() =>
        new(FileSystemScenarioRegistry.ResolveScenariosDirectory(null));

    [Theory]
    [InlineData("20,05", 20.05)]
    [InlineData("0,05", 0.05)]
    [InlineData("100.000", 100000)]
    [InlineData("112.000,50", 112000.50)]
    [InlineData("1.450.000 TL", 1450000)]
    [InlineData("92000", 92000)]
    [InlineData("20.08 mm", 20.08)]
    public void TurkishValueParser_ParsesTurkishAndStandardDecimals(string raw, double expected)
    {
        var parsed = TurkishValueParser.TryParseDecimal(raw);
        Assert.Equal((decimal)expected, parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-")]
    [InlineData("[EKSIK]")]
    [InlineData("N/A")]
    public void TurkishValueParser_NeverCoercesMissingToZero(string? raw)
    {
        Assert.Null(TurkishValueParser.TryParseDecimal(raw));
    }

    [Fact]
    public async Task S1_InsuranceClaim_ShowsTwoSeparateMismatches_AndRecalculatesAfterExpertCorrection()
    {
        // S1 Acceptance:
        // 100.000 TL limit, 90.000 TL adjuster, 112.000 TL invoice ->
        // +12.000 TL over limit AND +22.000 TL over adjuster.
        // After expert corrects invoice to 92.000 TL -> limit passes, only +2.000 TL adjuster mismatch remains.
        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();
        var registry = LoadRepoRegistry();

        var policyDoc = CreateDoc("s1_policy.pdf", "Police No: MSG-2026-K-100500\nTeminat Limiti: 100.000 TL", "h1");
        var adjusterDoc = CreateDoc("s1_adjuster.pdf", "Police No: MSG-2026-K-100500\nOnaylanan Hasar Bedeli: 90.000 TL", "h2");
        var invoiceDoc = CreateDoc("s1_invoice.pdf", "Police No: MSG-2026-K-100500\nGenel Toplam: 112.000 TL", "h3");
        db.Documents.AddRange(policyDoc, adjusterDoc, invoiceDoc);

        var reviewCase = new ReviewCase
        {
            Title = "S1 Hasar Dosyasi",
            ScenarioId = "insurance.claim",
            ScenarioVersion = "v1",
            Documents =
            [
                new CaseDocument { DocumentId = policyDoc.Id, Role = "policy", DisplayOrder = 1 },
                new CaseDocument { DocumentId = adjusterDoc.Id, Role = "adjuster_report", DisplayOrder = 2 },
                new CaseDocument { DocumentId = invoiceDoc.Id, Role = "repair_invoice", DisplayOrder = 3 }
            ]
        };
        db.Cases.Add(reviewCase);
        await db.SaveChangesAsync();

        var localReplies = new[]
        {
            """
            {
              "fields": [
                { "key": "policy_number", "rawValue": "MSG-2026-K-100500", "pageNumber": 1, "quote": "Police No: MSG-2026-K-100500" },
                { "key": "coverage_limit", "rawValue": "100.000 TL", "currency": "TRY", "pageNumber": 1, "quote": "Teminat Limiti: 100.000 TL" }
              ]
            }
            """,
            """
            {
              "fields": [
                { "key": "policy_number", "rawValue": "MSG-2026-K-100500", "pageNumber": 1, "quote": "Police No: MSG-2026-K-100500" },
                { "key": "approved_amount", "rawValue": "90.000 TL", "currency": "TRY", "pageNumber": 1, "quote": "Onaylanan Hasar Bedeli: 90.000 TL" }
              ]
            }
            """,
            """
            {
              "fields": [
                { "key": "policy_number", "rawValue": "MSG-2026-K-100500", "pageNumber": 1, "quote": "Police No: MSG-2026-K-100500" },
                { "key": "invoice_amount", "rawValue": "112.000 TL", "currency": "TRY", "pageNumber": 1, "quote": "Genel Toplam: 112.000 TL" }
              ]
            }
            """
        };

        var frontierCalled = false;
        var workflow = CreateWorkflow(db, registry, localReplies, onFrontierCalled: () => frontierCalled = true);

        var analyzed = await workflow.AnalyzeCaseAsync(reviewCase.Id, actor: "claims_expert");

        Assert.False(frontierCalled);
        Assert.False(analyzed.DataLeftNetwork);
        Assert.Equal(ProcessingStatus.Completed, analyzed.ProcessingStatus);
        Assert.Equal(RuleOutcome.Mismatch, analyzed.EvaluationOutcome);
        Assert.Equal(ReviewDecision.Pending, analyzed.ReviewDecision); // Never auto-decides payment!

        var limitRule = analyzed.RuleResults.Single(r => r.RuleId == "invoice_vs_policy_limit");
        var adjusterRule = analyzed.RuleResults.Single(r => r.RuleId == "invoice_vs_adjuster_amount");
        var policyMatchRuleBefore = analyzed.RuleResults.Single(r => r.RuleId == "policy_number_match_adjuster");

        Assert.Equal(RuleOutcome.Mismatch, limitRule.Outcome);
        Assert.Equal(12000m, limitRule.Difference);
        Assert.Equal("TRY", limitRule.Unit);

        Assert.Equal(RuleOutcome.Mismatch, adjusterRule.Outcome);
        Assert.Equal(22000m, adjusterRule.Difference);
        Assert.Equal("TRY", adjusterRule.Unit);

        // Expert corrects invoice amount from 112.000 TL to 92.000 TL.
        var invoiceEv = analyzed.FieldEvidences.Single(e => e.Role == "repair_invoice" && e.FieldKey == "invoice_amount");
        var corrected = await workflow.CorrectFieldAndReevaluateAsync(
            reviewCase.Id,
            invoiceEv.Id,
            newRawValue: "92.000 TL",
            newUnit: null,
            newCurrency: "TRY",
            actor: "claims_expert",
            reason: "Faturadaki 20.000 TL kapsam disi kalem dusuldu");

        var limitAfter = corrected.RuleResults.Single(r => r.RuleId == "invoice_vs_policy_limit");
        var adjusterAfter = corrected.RuleResults.Single(r => r.RuleId == "invoice_vs_adjuster_amount");
        var policyMatchRuleAfter = corrected.RuleResults.Single(r => r.RuleId == "policy_number_match_adjuster");

        Assert.Equal(RuleOutcome.Pass, limitAfter.Outcome);
        Assert.Equal(-8000m, limitAfter.Difference);

        Assert.Equal(RuleOutcome.Mismatch, adjusterAfter.Outcome);
        Assert.Equal(2000m, adjusterAfter.Difference);

        // Unaffected rule was NOT deleted/recreated (incremental re-evaluation Ü4).
        Assert.Equal(policyMatchRuleBefore.Id, policyMatchRuleAfter.Id);

        // Revision history preserves old value, actor, reason and scenario version.
        var rev = Assert.Single(corrected.FieldRevisions);
        Assert.Equal("112.000 TL", rev.OldRawValue);
        Assert.Equal("92.000 TL", rev.NewRawValue);
        Assert.Equal("claims_expert", rev.Actor);
        Assert.Equal("v1", rev.ScenarioVersion);
        Assert.Contains("kapsam disi", rev.Reason);
    }

    [Fact]
    public void S1_MissingCurrency_ProducesUnknownInsteadOfZeroOrPass()
    {
        var registry = LoadRepoRegistry();
        var s1 = registry.GetScenario("insurance.claim", "v1")!;
        var caseId = Guid.NewGuid();
        var docId = Guid.NewGuid();

        var evidences = new List<CaseFieldEvidence>
        {
            new() { CaseId = caseId, DocumentId = docId, Role = "policy", FieldKey = "policy_number", RawValue = "MSG-1", NormalizedText = "MSG-1" },
            new() { CaseId = caseId, DocumentId = docId, Role = "policy", FieldKey = "coverage_limit", RawValue = "100.000 TL", NormalizedNumber = 100000m, Currency = "TRY" },
            new() { CaseId = caseId, DocumentId = docId, Role = "adjuster_report", FieldKey = "policy_number", RawValue = "MSG-1", NormalizedText = "MSG-1" },
            new() { CaseId = caseId, DocumentId = docId, Role = "adjuster_report", FieldKey = "approved_amount", RawValue = "90.000 TL", NormalizedNumber = 90000m, Currency = "TRY" },
            new() { CaseId = caseId, DocumentId = docId, Role = "repair_invoice", FieldKey = "policy_number", RawValue = "MSG-1", NormalizedText = "MSG-1" },
            new() { CaseId = caseId, DocumentId = docId, Role = "repair_invoice", FieldKey = "invoice_amount", RawValue = "80.000", NormalizedNumber = 80000m, Currency = null }
        };

        var results = ScenarioRuleEngine.Evaluate(caseId, s1, evidences);

        Assert.Equal(RuleOutcome.Unknown, results.Single(r => r.RuleId == "invoice_vs_policy_limit").Outcome);
        Assert.Equal(RuleOutcome.Unknown, results.Single(r => r.RuleId == "invoice_vs_adjuster_amount").Outcome);
        Assert.Equal(RuleOutcome.Unknown, ScenarioRuleEngine.ComputeAggregateOutcome(results));
    }

    [Fact]
    public async Task S2_ManufacturingQc_HandlesInclusiveTolerance_TurkishCommas_MissingValue_AndUnknownUnit()
    {
        // S2 Acceptance:
        // Diameter 20,00 ± 0,05 mm:
        //   Row 1: 20,05 mm -> Pass (inclusive upper bound)
        //   Row 2: 20,08 mm -> Mismatch (+0,03 mm exceedance)
        //   Row 3: blank measured value -> Unknown (never 0)
        //   Row 4: unknown unit "?" -> Unknown
        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();
        var registry = LoadRepoRegistry();

        var qcDoc = CreateDoc(
            "s2_qc_report.pdf",
            "1 | Cap | 20,00 | 0,05 | 20,05 | mm\n2 | Cap | 20,00 | 0,05 | 20,08 | mm\n3 | Cap | 20,00 | 0,05 | | mm\n4 | Boy | 50,00 | 0,10 | 50,02 | ?",
            "h-qc");
        db.Documents.Add(qcDoc);

        var reviewCase = new ReviewCase
        {
            Title = "S2 Kalite Raporu LOT-2026-088",
            ScenarioId = "manufacturing.qc",
            ScenarioVersion = "v1",
            Documents = [new CaseDocument { DocumentId = qcDoc.Id, Role = "qc_report", DisplayOrder = 1 }]
        };
        db.Cases.Add(reviewCase);
        await db.SaveChangesAsync();

        var localReplies = new[]
        {
            """
            {
              "rows": [
                {
                  "rowIndex": 1,
                  "fields": [
                    { "key": "part_code", "rawValue": "P-4020", "pageNumber": 1, "quote": "1 | Cap | 20,00 | 0,05 | 20,05 | mm" },
                    { "key": "lot_number", "rawValue": "LOT-2026-088", "pageNumber": 1 },
                    { "key": "measurement_name", "rawValue": "Çap", "pageNumber": 1 },
                    { "key": "nominal_value", "rawValue": "20,00", "pageNumber": 1 },
                    { "key": "tolerance_value", "rawValue": "0,05", "pageNumber": 1 },
                    { "key": "measured_value", "rawValue": "20,05", "pageNumber": 1, "quote": "1 | Cap | 20,00 | 0,05 | 20,05 | mm" },
                    { "key": "unit", "rawValue": "mm", "pageNumber": 1 }
                  ]
                },
                {
                  "rowIndex": 2,
                  "fields": [
                    { "key": "part_code", "rawValue": "P-4020", "pageNumber": 1 },
                    { "key": "lot_number", "rawValue": "LOT-2026-088", "pageNumber": 1 },
                    { "key": "measurement_name", "rawValue": "Çap", "pageNumber": 1 },
                    { "key": "nominal_value", "rawValue": "20,00", "pageNumber": 1 },
                    { "key": "tolerance_value", "rawValue": "0,05", "pageNumber": 1 },
                    { "key": "measured_value", "rawValue": "20,08", "pageNumber": 1, "quote": "2 | Cap | 20,00 | 0,05 | 20,08 | mm" },
                    { "key": "unit", "rawValue": "mm", "pageNumber": 1 }
                  ]
                },
                {
                  "rowIndex": 3,
                  "fields": [
                    { "key": "part_code", "rawValue": "P-4020", "pageNumber": 1 },
                    { "key": "lot_number", "rawValue": "LOT-2026-088", "pageNumber": 1 },
                    { "key": "measurement_name", "rawValue": "Çap", "pageNumber": 1 },
                    { "key": "nominal_value", "rawValue": "20,00", "pageNumber": 1 },
                    { "key": "tolerance_value", "rawValue": "0,05", "pageNumber": 1 },
                    { "key": "measured_value", "rawValue": null, "pageNumber": 1, "quote": "3 | Cap | 20,00 | 0,05 | | mm" },
                    { "key": "unit", "rawValue": "mm", "pageNumber": 1 }
                  ]
                },
                {
                  "rowIndex": 4,
                  "fields": [
                    { "key": "part_code", "rawValue": "P-4020", "pageNumber": 1 },
                    { "key": "lot_number", "rawValue": "LOT-2026-088", "pageNumber": 1 },
                    { "key": "measurement_name", "rawValue": "Boy", "pageNumber": 1 },
                    { "key": "nominal_value", "rawValue": "50,00", "pageNumber": 1 },
                    { "key": "tolerance_value", "rawValue": "0,10", "pageNumber": 1 },
                    { "key": "measured_value", "rawValue": "50,02", "pageNumber": 1 },
                    { "key": "unit", "rawValue": "?", "pageNumber": 1 }
                  ]
                }
              ]
            }
            """
        };

        var workflow = CreateWorkflow(db, registry, localReplies);
        var analyzed = await workflow.AnalyzeCaseAsync(reviewCase.Id, actor: "qc_engineer");

        Assert.Equal(ProcessingStatus.Completed, analyzed.ProcessingStatus);
        Assert.Equal(RuleOutcome.Mismatch, analyzed.EvaluationOutcome);
        Assert.Equal(ReviewDecision.Pending, analyzed.ReviewDecision); // Lot release stays with human!
        Assert.False(analyzed.DataLeftNetwork);

        var row1 = analyzed.RuleResults.Single(r => r.RowIndex == 1);
        var row2 = analyzed.RuleResults.Single(r => r.RowIndex == 2);
        var row3 = analyzed.RuleResults.Single(r => r.RowIndex == 3);
        var row4 = analyzed.RuleResults.Single(r => r.RowIndex == 4);

        Assert.Equal(RuleOutcome.Pass, row1.Outcome);
        Assert.Equal(0m, row1.Difference);
        Assert.Equal("mm", row1.Unit);

        Assert.Equal(RuleOutcome.Mismatch, row2.Outcome);
        Assert.Equal(0.03m, row2.Difference);
        Assert.Equal("mm", row2.Unit);

        Assert.Equal(RuleOutcome.Unknown, row3.Outcome);
        Assert.Equal(RuleOutcome.Unknown, row4.Outcome);

        // Source traceability: row 2 finding links back to row 2 evidences with page 1 & quote.
        var row2Evidence = analyzed.FieldEvidences.Single(e => e.RowIndex == 2 && e.FieldKey == "measured_value");
        Assert.Contains(row2Evidence.Id.ToString(), row2.EvidenceIdsJson);
        Assert.Equal(1, row2Evidence.PageNumber);
        Assert.Contains("20,08", row2Evidence.Quote);
    }

    [Fact]
    public async Task LegacyInsuranceDocuments_RetainIdPdfAndDecisionWithDefaultScenarioMapping()
    {
        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();

        var legacyId = Guid.NewGuid();
        var pdfBytes = new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x34 };
        db.Documents.Add(new InsuranceDocument
        {
            Id = legacyId,
            FileName = "legacy_kasko.pdf",
            Sha256Hash = "legacy-hash",
            PolicyNumber = "MSG-2025-001",
            TotalAmountTry = 45000m,
            Category = DocumentCategory.Policy,
            ComplianceStatus = ComplianceStatus.Compliant,
            Status = ProcessingStatus.Completed,
            ReviewDecision = ReviewDecision.Approved,
            ReviewedBy = "senior_handler"
        });
        db.DocumentFiles.Add(new DocumentFile { DocumentId = legacyId, Content = pdfBytes });
        await db.SaveChangesAsync();

        await using var verifyDb = fixture.CreateContext();
        var reloaded = await verifyDb.Documents.AsNoTracking().SingleAsync(d => d.Id == legacyId);
        var file = await verifyDb.DocumentFiles.AsNoTracking().SingleAsync(f => f.DocumentId == legacyId);

        Assert.Equal(legacyId, reloaded.Id);
        Assert.Equal("insurance.claim.v1", reloaded.ScenarioId);
        Assert.Equal("MSG-2025-001", reloaded.PolicyNumber);
        Assert.Equal(45000m, reloaded.TotalAmountTry);
        Assert.Equal(ReviewDecision.Approved, reloaded.ReviewDecision);
        Assert.Equal(pdfBytes, file.Content);
    }

    private static InsuranceDocument CreateDoc(string fileName, string text, string sha) =>
        new()
        {
            FileName = fileName,
            Sha256Hash = sha,
            ExtractedText = text,
            PageCount = 1,
            Status = ProcessingStatus.Completed
        };

    private static ScenarioCaseWorkflow CreateWorkflow(
        MesLocalLlm.Infrastructure.Data.AppDbContext db,
        IScenarioRegistry registry,
        string[] localReplies,
        Action? onFrontierCalled = null)
    {
        var settings = new SystemSettings
        {
            Id = 1,
            LocalLlmEndpoint = "http://localhost:11434/v1",
            LocalLlmModel = "qwen2.5:3b",
            DefaultEgressPolicy = DataEgressPolicy.LocalOnly
        };

        return new ScenarioCaseWorkflow(
            db,
            registry,
            new FixedSettingsService(settings),
            new FakeClientFactory(new ScriptedChatClient(localReplies), onFrontierCalled),
            NullLogger<ScenarioCaseWorkflow>.Instance);
    }

    private sealed class FixedSettingsService(SystemSettings settings) : ISettingsService
    {
        public Task<SystemSettings> GetSettingsAsync(CancellationToken cancellationToken = default) => Task.FromResult(settings);
        public Task<SystemSettings> UpdateSettingsAsync(SystemSettings updated, CancellationToken cancellationToken = default) => Task.FromResult(updated);
    }

    private sealed class FakeClientFactory(IChatClient local, Action? onFrontierCalled) : ILlmChatClientFactory
    {
        public IChatClient CreateLocalClient(SystemSettings settings) => local;
        public IChatClient CreateFrontierClient(SystemSettings settings)
        {
            onFrontierCalled?.Invoke();
            throw new InvalidOperationException("Frontier client must never be called in LocalOnly scenario demos.");
        }
    }

    private sealed class ScriptedChatClient(IEnumerable<string> replies) : IChatClient
    {
        private readonly Queue<string> _replies = new(replies);

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var next = _replies.Count > 0 ? _replies.Dequeue() : "{}";
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, next)));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var reply = await GetResponseAsync(messages, options, cancellationToken);
            yield return new ChatResponseUpdate(ChatRole.Assistant, reply.Text);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
