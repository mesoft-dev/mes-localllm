using MesLocalLlm.Agents.Clients;
using MesLocalLlm.Agents.Workflows;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Core.Scenarios;
using MesLocalLlm.Infrastructure.Scenarios;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace MesLocalLlm.Tests;

/// <summary>
/// Stage 3 acceptance tests:
/// - S3 Logistics partial delivery reconciliation (100 dispatched, 60+35, duplicate receipt, +5 closes gap,
///   other shipment &amp; koli distractors excluded, conflicting receipt version -> Unknown)
/// - 4th-scenario generality test with zero core/DB/UI changes
/// - 9-case common demo exit gate (3 scenarios x {Pass, Mismatch, Unknown}) with source page traceability &amp; zero egress
/// </summary>
public sealed class LogisticsAndGeneralityTests
{
    private static FileSystemScenarioRegistry LoadRepoRegistry() =>
        new(FileSystemScenarioRegistry.ResolveScenariosDirectory(null));

    [Fact]
    public async Task S3_LogisticsDelivery_ReconcilesPartialReceipts_DeduplicatesCopies_IgnoresOtherShipmentOrUnit_AndClosesDeficit()
    {
        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();
        var registry = LoadRepoRegistry();

        var dispatchDoc = CreateDoc("s3_dispatch_100.pdf", "SHP-2026-0100 | SKU-550 | 100 | adet", "d1");
        var receipt1Doc = CreateDoc("s3_receipt_01_60.pdf", "SHP-2026-0100 | TSL-001 | SKU-550 | 60 | adet", "r1");
        var receipt2Doc = CreateDoc("s3_receipt_02_35.pdf", "SHP-2026-0100 | TSL-002 | SKU-550 | 35 | adet", "r2");
        var receipt2DupDoc = CreateDoc("s3_receipt_02_copy.pdf", "SHP-2026-0100 | TSL-002 | SKU-550 | 35 | adet", "r2-copy");
        var distractorDoc = CreateDoc("s3_distractor.pdf", "SHP-2026-9999 SKU-550 5 adet & SHP-2026-0100 SKU-550 5 koli", "r-dist");

        db.Documents.AddRange(dispatchDoc, receipt1Doc, receipt2Doc, receipt2DupDoc, distractorDoc);

        var reviewCase = new ReviewCase
        {
            Title = "S3 Kismi Teslimat SHP-2026-0100",
            ScenarioId = "logistics.delivery",
            ScenarioVersion = "v1",
            Documents =
            [
                new CaseDocument { DocumentId = dispatchDoc.Id, Role = "dispatch_note", DisplayOrder = 1 },
                new CaseDocument { DocumentId = receipt1Doc.Id, Role = "delivery_receipt", DisplayOrder = 2 },
                new CaseDocument { DocumentId = receipt2Doc.Id, Role = "delivery_receipt", DisplayOrder = 3 },
                new CaseDocument { DocumentId = receipt2DupDoc.Id, Role = "delivery_receipt", DisplayOrder = 4 },
                new CaseDocument { DocumentId = distractorDoc.Id, Role = "delivery_receipt", DisplayOrder = 5 }
            ]
        };
        db.Cases.Add(reviewCase);
        await db.SaveChangesAsync();

        var initialReplies = new[]
        {
            """
            { "rows": [{ "rowIndex": 1, "fields": [
              { "key": "shipment_no", "rawValue": "SHP-2026-0100", "pageNumber": 1 },
              { "key": "item_code", "rawValue": "SKU-550", "pageNumber": 1 },
              { "key": "expected_quantity", "rawValue": "100", "pageNumber": 1, "quote": "SHP-2026-0100 | SKU-550 | 100 | adet" },
              { "key": "unit", "rawValue": "adet", "pageNumber": 1 }
            ]}]}
            """,
            """
            { "rows": [{ "rowIndex": 1, "fields": [
              { "key": "shipment_no", "rawValue": "SHP-2026-0100", "pageNumber": 1 },
              { "key": "receipt_no", "rawValue": "TSL-001", "pageNumber": 1 },
              { "key": "item_code", "rawValue": "SKU-550", "pageNumber": 1 },
              { "key": "delivered_quantity", "rawValue": "60", "pageNumber": 1, "quote": "TSL-001 | 60 | adet" },
              { "key": "unit", "rawValue": "adet", "pageNumber": 1 }
            ]}]}
            """,
            """
            { "rows": [{ "rowIndex": 1, "fields": [
              { "key": "shipment_no", "rawValue": "SHP-2026-0100", "pageNumber": 1 },
              { "key": "receipt_no", "rawValue": "TSL-002", "pageNumber": 1 },
              { "key": "item_code", "rawValue": "SKU-550", "pageNumber": 1 },
              { "key": "delivered_quantity", "rawValue": "35", "pageNumber": 1, "quote": "TSL-002 | 35 | adet" },
              { "key": "unit", "rawValue": "adet", "pageNumber": 1 }
            ]}]}
            """,
            // Exact duplicate copy of TSL-002 (35 adet) -> must NOT double count!
            """
            { "rows": [{ "rowIndex": 1, "fields": [
              { "key": "shipment_no", "rawValue": "SHP-2026-0100", "pageNumber": 1 },
              { "key": "receipt_no", "rawValue": "TSL-002", "pageNumber": 1 },
              { "key": "item_code", "rawValue": "SKU-550", "pageNumber": 1 },
              { "key": "delivered_quantity", "rawValue": "35", "pageNumber": 1 },
              { "key": "unit", "rawValue": "adet", "pageNumber": 1 }
            ]}]}
            """,
            // Distractors: different shipment (SHP-2026-9999) + different unit (koli) -> neither enters sum!
            """
            { "rows": [
              { "rowIndex": 1, "fields": [
                { "key": "shipment_no", "rawValue": "SHP-2026-9999", "pageNumber": 1 },
                { "key": "receipt_no", "rawValue": "TSL-099", "pageNumber": 1 },
                { "key": "item_code", "rawValue": "SKU-550", "pageNumber": 1 },
                { "key": "delivered_quantity", "rawValue": "5", "pageNumber": 1 },
                { "key": "unit", "rawValue": "adet", "pageNumber": 1 }
              ]},
              { "rowIndex": 2, "fields": [
                { "key": "shipment_no", "rawValue": "SHP-2026-0100", "pageNumber": 1 },
                { "key": "receipt_no", "rawValue": "TSL-100", "pageNumber": 1 },
                { "key": "item_code", "rawValue": "SKU-550", "pageNumber": 1 },
                { "key": "delivered_quantity", "rawValue": "5", "pageNumber": 1 },
                { "key": "unit", "rawValue": "koli", "pageNumber": 1 }
              ]}
            ]}
            """
        };

        var workflow1 = CreateWorkflow(db, registry, initialReplies);
        var analyzed1 = await workflow1.AnalyzeCaseAsync(reviewCase.Id, actor: "warehouse_lead");

        Assert.False(analyzed1.DataLeftNetwork);
        Assert.Equal(RuleOutcome.Mismatch, analyzed1.EvaluationOutcome);
        var rule1 = Assert.Single(analyzed1.RuleResults);
        Assert.Equal(-5m, rule1.Difference);
        Assert.Equal("adet", rule1.Unit);

        // Attach a new 5 adet receipt (TSL-003) -> open deficit closes completely (Pass, diff = 0).
        var receipt3Doc = CreateDoc("s3_receipt_03_5.pdf", "SHP-2026-0100 | TSL-003 | SKU-550 | 5 | adet", "r3");
        db.Documents.Add(receipt3Doc);
        db.CaseDocuments.Add(new CaseDocument
        {
            CaseId = reviewCase.Id,
            DocumentId = receipt3Doc.Id,
            Role = "delivery_receipt",
            DisplayOrder = 6
        });
        await db.SaveChangesAsync();

        var closingReplies = initialReplies.Append(
            """
            { "rows": [{ "rowIndex": 1, "fields": [
              { "key": "shipment_no", "rawValue": "SHP-2026-0100", "pageNumber": 1 },
              { "key": "receipt_no", "rawValue": "TSL-003", "pageNumber": 1 },
              { "key": "item_code", "rawValue": "SKU-550", "pageNumber": 1 },
              { "key": "delivered_quantity", "rawValue": "5", "pageNumber": 1 },
              { "key": "unit", "rawValue": "adet", "pageNumber": 1 }
            ]}]}
            """).ToArray();

        var workflow2 = CreateWorkflow(db, registry, closingReplies);
        var analyzed2 = await workflow2.AnalyzeCaseAsync(reviewCase.Id, actor: "warehouse_lead");

        Assert.Equal(RuleOutcome.Pass, analyzed2.EvaluationOutcome);
        var rule2 = Assert.Single(analyzed2.RuleResults);
        Assert.Equal(0m, rule2.Difference);
    }

    [Fact]
    public void S3_ConflictingReceiptVersions_YieldUnknownForManualReview()
    {
        var registry = LoadRepoRegistry();
        var s3 = registry.GetScenario("logistics.delivery", "v1")!;
        var caseId = Guid.NewGuid();
        var d1 = Guid.NewGuid();
        var r1 = Guid.NewGuid();
        var r2 = Guid.NewGuid();

        var evidences = new List<CaseFieldEvidence>
        {
            new() { CaseId = caseId, DocumentId = d1, Role = "dispatch_note", RowIndex = 1, FieldKey = "shipment_no", RawValue = "SHP-1" },
            new() { CaseId = caseId, DocumentId = d1, Role = "dispatch_note", RowIndex = 1, FieldKey = "item_code", RawValue = "SKU-1" },
            new() { CaseId = caseId, DocumentId = d1, Role = "dispatch_note", RowIndex = 1, FieldKey = "expected_quantity", RawValue = "100", NormalizedNumber = 100m },
            new() { CaseId = caseId, DocumentId = d1, Role = "dispatch_note", RowIndex = 1, FieldKey = "unit", RawValue = "adet", Unit = "adet" },

            // Same receipt_no TSL-002 appears with conflicting quantities (35 vs 40) -> Unknown!
            new() { CaseId = caseId, DocumentId = r1, Role = "delivery_receipt", RowIndex = 1, FieldKey = "shipment_no", RawValue = "SHP-1" },
            new() { CaseId = caseId, DocumentId = r1, Role = "delivery_receipt", RowIndex = 1, FieldKey = "receipt_no", RawValue = "TSL-002" },
            new() { CaseId = caseId, DocumentId = r1, Role = "delivery_receipt", RowIndex = 1, FieldKey = "item_code", RawValue = "SKU-1" },
            new() { CaseId = caseId, DocumentId = r1, Role = "delivery_receipt", RowIndex = 1, FieldKey = "delivered_quantity", RawValue = "35", NormalizedNumber = 35m },
            new() { CaseId = caseId, DocumentId = r1, Role = "delivery_receipt", RowIndex = 1, FieldKey = "unit", RawValue = "adet", Unit = "adet" },

            new() { CaseId = caseId, DocumentId = r2, Role = "delivery_receipt", RowIndex = 1, FieldKey = "shipment_no", RawValue = "SHP-1" },
            new() { CaseId = caseId, DocumentId = r2, Role = "delivery_receipt", RowIndex = 1, FieldKey = "receipt_no", RawValue = "TSL-002" },
            new() { CaseId = caseId, DocumentId = r2, Role = "delivery_receipt", RowIndex = 1, FieldKey = "item_code", RawValue = "SKU-1" },
            new() { CaseId = caseId, DocumentId = r2, Role = "delivery_receipt", RowIndex = 1, FieldKey = "delivered_quantity", RawValue = "40", NormalizedNumber = 40m },
            new() { CaseId = caseId, DocumentId = r2, Role = "delivery_receipt", RowIndex = 1, FieldKey = "unit", RawValue = "adet", Unit = "adet" }
        };

        var results = ScenarioRuleEngine.Evaluate(caseId, s3, evidences);
        var result = Assert.Single(results);
        Assert.Equal(RuleOutcome.Unknown, result.Outcome);
    }

    [Fact]
    public async Task FourthScenario_RunsEndToEndWithOnlyDeclarativeJson_ZeroCoreOrDbChanges()
    {
        // Generality proof: a brand-new 4th domain (Procurement PO vs Supplier Invoice)
        // runs purely by adding scenarios/procurement.po_invoice/v1/scenario.json.
        var tempRoot = Path.Combine(Path.GetTempPath(), $"mes_gen4_{Guid.NewGuid():N}");
        var scDir = Path.Combine(tempRoot, "procurement.po_invoice", "v1");
        Directory.CreateDirectory(scDir);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(scDir, "scenario.json"), """
                {
                  "id": "procurement.po_invoice",
                  "version": "v1",
                  "name": "Satın Alma — Sipariş & Fatura Kontrolü",
                  "description": "Dördüncü sektör denemesi: çekirdek değişikliği olmadan çalışır.",
                  "maxEgressPolicy": "LocalOnly",
                  "roles": [
                    { "id": "purchase_order", "label": "Satın Alma Siparişi", "minCount": 1, "maxCount": 1, "repeatingRows": false },
                    { "id": "supplier_invoice", "label": "Tedarikçi Faturası", "minCount": 1, "maxCount": 1, "repeatingRows": false }
                  ],
                  "fields": [
                    { "key": "po_number", "label": "PO No", "role": "purchase_order", "dataType": "string", "required": true },
                    { "key": "approved_budget", "label": "Onaylı Bütçe", "role": "purchase_order", "dataType": "currency_amount", "required": true },
                    { "key": "po_number", "label": "Fatura PO No", "role": "supplier_invoice", "dataType": "string", "required": true },
                    { "key": "billed_amount", "label": "Fatura Tutarı", "role": "supplier_invoice", "dataType": "currency_amount", "required": true }
                  ],
                  "rules": [
                    {
                      "id": "po_number_match",
                      "title": "PO Numarası Eşleşmesi",
                      "operation": "equals",
                      "leftRole": "purchase_order",
                      "leftFieldKey": "po_number",
                      "rightRole": "supplier_invoice",
                      "rightFieldKey": "po_number"
                    },
                    {
                      "id": "invoice_within_budget",
                      "title": "Fatura ≤ Onaylı Bütçe",
                      "operation": "difference_max",
                      "leftRole": "supplier_invoice",
                      "leftFieldKey": "billed_amount",
                      "rightRole": "purchase_order",
                      "rightFieldKey": "approved_budget",
                      "requireSameCurrency": true
                    }
                  ]
                }
                """);

            var registry = new FileSystemScenarioRegistry(tempRoot);
            Assert.Empty(registry.GetLoadErrors());
            Assert.NotNull(registry.GetScenario("procurement.po_invoice", "v1"));

            using var fixture = new TestDatabase();
            await using var db = fixture.CreateContext();

            var poDoc = CreateDoc("po.pdf", "PO No: PO-2026-77 | Onayli Butce: 50.000 EUR", "po-hash");
            var invDoc = CreateDoc("inv.pdf", "PO No: PO-2026-77 | Fatura Tutari: 54.500 EUR", "inv-hash");
            db.Documents.AddRange(poDoc, invDoc);

            var reviewCase = new ReviewCase
            {
                Title = "PO-2026-77 Kontrol",
                ScenarioId = "procurement.po_invoice",
                ScenarioVersion = "v1",
                Documents =
                [
                    new CaseDocument { DocumentId = poDoc.Id, Role = "purchase_order", DisplayOrder = 1 },
                    new CaseDocument { DocumentId = invDoc.Id, Role = "supplier_invoice", DisplayOrder = 2 }
                ]
            };
            db.Cases.Add(reviewCase);
            await db.SaveChangesAsync();

            var replies = new[]
            {
                """{ "fields": [{ "key": "po_number", "rawValue": "PO-2026-77", "pageNumber": 1 }, { "key": "approved_budget", "rawValue": "50.000 EUR", "currency": "EUR", "pageNumber": 1 }] }""",
                """{ "fields": [{ "key": "po_number", "rawValue": "PO-2026-77", "pageNumber": 1 }, { "key": "billed_amount", "rawValue": "54.500 EUR", "currency": "EUR", "pageNumber": 1 }] }"""
            };

            var workflow = CreateWorkflow(db, registry, replies);
            var analyzed = await workflow.AnalyzeCaseAsync(reviewCase.Id, actor: "buyer");

            Assert.Equal(ProcessingStatus.Completed, analyzed.ProcessingStatus);
            Assert.Equal(RuleOutcome.Mismatch, analyzed.EvaluationOutcome);
            Assert.False(analyzed.DataLeftNetwork);
            Assert.Equal(RuleOutcome.Pass, analyzed.RuleResults.Single(r => r.RuleId == "po_number_match").Outcome);
            var budgetRule = analyzed.RuleResults.Single(r => r.RuleId == "invoice_within_budget");
            Assert.Equal(RuleOutcome.Mismatch, budgetRule.Outcome);
            Assert.Equal(4500m, budgetRule.Difference);
            Assert.Equal("EUR", budgetRule.Unit);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Theory]
    [InlineData("insurance.claim", "Pass")]
    [InlineData("insurance.claim", "Mismatch")]
    [InlineData("insurance.claim", "Unknown")]
    [InlineData("manufacturing.qc", "Pass")]
    [InlineData("manufacturing.qc", "Mismatch")]
    [InlineData("manufacturing.qc", "Unknown")]
    [InlineData("logistics.delivery", "Pass")]
    [InlineData("logistics.delivery", "Mismatch")]
    [InlineData("logistics.delivery", "Unknown")]
    public async Task CommonDemoExitGate_AllNineSamples_VerifyExpectedOutcomeSourcePageAndZeroExternalCalls(
        string scenarioId,
        string expectedOutcomeName)
    {
        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();
        var registry = LoadRepoRegistry();
        var expectedOutcome = Enum.Parse<RuleOutcome>(expectedOutcomeName);

        var (caseId, replies) = await SeedDemoCaseAsync(db, scenarioId, expectedOutcome);
        var externalCalled = false;
        var workflow = CreateWorkflow(db, registry, replies, onFrontierCalled: () => externalCalled = true);

        var analyzed = await workflow.AnalyzeCaseAsync(caseId, actor: "demo_runner");

        Assert.False(externalCalled);
        Assert.False(analyzed.DataLeftNetwork);
        Assert.Equal(DataEgressPolicy.LocalOnly, analyzed.AppliedEgressPolicy);
        Assert.Equal(ProcessingStatus.Completed, analyzed.ProcessingStatus);
        Assert.Equal(expectedOutcome, analyzed.EvaluationOutcome);
        Assert.NotEmpty(analyzed.RuleResults);
        Assert.All(analyzed.FieldEvidences, ev => Assert.True(ev.PageNumber >= 1));
    }

    private static async Task<(Guid CaseId, string[] Replies)> SeedDemoCaseAsync(
        MesLocalLlm.Infrastructure.Data.AppDbContext db,
        string scenarioId,
        RuleOutcome target)
    {
        if (scenarioId == "insurance.claim")
        {
            var d1 = CreateDoc("p.pdf", "Police No: P1 | Teminat Limiti: 100.000 TL", $"h1-{target}");
            var d2 = CreateDoc("a.pdf", "Police No: P1 | Eksper: 90.000 TL", $"h2-{target}");
            var d3 = CreateDoc("i.pdf", "Police No: P1 | Fatura", $"h3-{target}");
            db.Documents.AddRange(d1, d2, d3);
            var c = new ReviewCase
            {
                Title = $"S1-{target}",
                ScenarioId = scenarioId,
                ScenarioVersion = "v1",
                Documents =
                [
                    new CaseDocument { DocumentId = d1.Id, Role = "policy", DisplayOrder = 1 },
                    new CaseDocument { DocumentId = d2.Id, Role = "adjuster_report", DisplayOrder = 2 },
                    new CaseDocument { DocumentId = d3.Id, Role = "repair_invoice", DisplayOrder = 3 }
                ]
            };
            db.Cases.Add(c);
            await db.SaveChangesAsync();

            var invoiceJson = target switch
            {
                RuleOutcome.Pass => """{ "fields": [{ "key": "policy_number", "rawValue": "P1", "pageNumber": 1 }, { "key": "invoice_amount", "rawValue": "85.000 TL", "currency": "TRY", "pageNumber": 1 }] }""",
                RuleOutcome.Mismatch => """{ "fields": [{ "key": "policy_number", "rawValue": "P1", "pageNumber": 1 }, { "key": "invoice_amount", "rawValue": "112.000 TL", "currency": "TRY", "pageNumber": 1 }] }""",
                _ => """{ "fields": [{ "key": "policy_number", "rawValue": "P1", "pageNumber": 1 }, { "key": "invoice_amount", "rawValue": "85.000", "currency": null, "pageNumber": 1 }] }"""
            };

            return (c.Id,
            [
                """{ "fields": [{ "key": "policy_number", "rawValue": "P1", "pageNumber": 1 }, { "key": "coverage_limit", "rawValue": "100.000 TL", "currency": "TRY", "pageNumber": 1 }] }""",
                """{ "fields": [{ "key": "policy_number", "rawValue": "P1", "pageNumber": 1 }, { "key": "approved_amount", "rawValue": "90.000 TL", "currency": "TRY", "pageNumber": 1 }] }""",
                invoiceJson
            ]);
        }

        if (scenarioId == "manufacturing.qc")
        {
            var d = CreateDoc("qc.pdf", "Cap 20,00 ± 0,05 mm", $"qc-{target}");
            db.Documents.Add(d);
            var c = new ReviewCase
            {
                Title = $"S2-{target}",
                ScenarioId = scenarioId,
                ScenarioVersion = "v1",
                Documents = [new CaseDocument { DocumentId = d.Id, Role = "qc_report", DisplayOrder = 1 }]
            };
            db.Cases.Add(c);
            await db.SaveChangesAsync();

            var measured = target switch
            {
                RuleOutcome.Pass => "\"20,05\"",
                RuleOutcome.Mismatch => "\"20,08\"",
                _ => "null"
            };

            return (c.Id,
            [
                $$"""
                { "rows": [{ "rowIndex": 1, "fields": [
                  { "key": "part_code", "rawValue": "P-1", "pageNumber": 1 },
                  { "key": "lot_number", "rawValue": "L-1", "pageNumber": 1 },
                  { "key": "measurement_name", "rawValue": "Çap", "pageNumber": 1 },
                  { "key": "nominal_value", "rawValue": "20,00", "pageNumber": 1 },
                  { "key": "tolerance_value", "rawValue": "0,05", "pageNumber": 1 },
                  { "key": "measured_value", "rawValue": {{measured}}, "pageNumber": 1 },
                  { "key": "unit", "rawValue": "mm", "pageNumber": 1 }
                ]}]}
                """
            ]);
        }

        // logistics.delivery
        var disp = CreateDoc("disp.pdf", "SHP-1 | SKU-1 | 100 | adet", $"disp-{target}");
        var rec = CreateDoc("rec.pdf", "SHP-1 | TSL-1 | SKU-1 | adet", $"rec-{target}");
        db.Documents.AddRange(disp, rec);
        var lc = new ReviewCase
        {
            Title = $"S3-{target}",
            ScenarioId = scenarioId,
            ScenarioVersion = "v1",
            Documents =
            [
                new CaseDocument { DocumentId = disp.Id, Role = "dispatch_note", DisplayOrder = 1 },
                new CaseDocument { DocumentId = rec.Id, Role = "delivery_receipt", DisplayOrder = 2 }
            ]
        };
        db.Cases.Add(lc);
        await db.SaveChangesAsync();

        var deliveredQty = target switch
        {
            RuleOutcome.Pass => "\"100\"",
            RuleOutcome.Mismatch => "\"95\"",
            _ => "null"
        };

        return (lc.Id,
        [
            """{ "rows": [{ "rowIndex": 1, "fields": [{ "key": "shipment_no", "rawValue": "SHP-1", "pageNumber": 1 }, { "key": "item_code", "rawValue": "SKU-1", "pageNumber": 1 }, { "key": "expected_quantity", "rawValue": "100", "pageNumber": 1 }, { "key": "unit", "rawValue": "adet", "pageNumber": 1 }]}]}""",
            $$"""{ "rows": [{ "rowIndex": 1, "fields": [{ "key": "shipment_no", "rawValue": "SHP-1", "pageNumber": 1 }, { "key": "receipt_no", "rawValue": "TSL-1", "pageNumber": 1 }, { "key": "item_code", "rawValue": "SKU-1", "pageNumber": 1 }, { "key": "delivered_quantity", "rawValue": {{deliveredQty}}, "pageNumber": 1 }, { "key": "unit", "rawValue": "adet", "pageNumber": 1 }]}]}"""
        ]);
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
            throw new InvalidOperationException("Frontier must never be invoked.");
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
