using System.Collections;
using System.Data.Common;
using System.Text;
using MesLocalLlm.Agents.Clients;
using MesLocalLlm.Agents.Workflows;
using MesLocalLlm.Api.Endpoints;
using MesLocalLlm.Core.DTOs;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Core.Scenarios;
using MesLocalLlm.Infrastructure.Data;
using MesLocalLlm.Infrastructure.Scenarios;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace MesLocalLlm.Tests;

/// <summary>
/// Regression and benchmark tests verifying that case detail and workflow queries
/// use projected split queries with linear SQL row reads and zero ExtractedText reads
/// where document text is not needed.
/// </summary>
public sealed class CaseQueryPerformanceTests
{
    private const int DocumentTextLength = 20_000;

    private static FileSystemScenarioRegistry LoadRepoRegistry() =>
        new(FileSystemScenarioRegistry.ResolveScenariosDirectory(null));

    [Fact]
    public async Task BuildCaseDetailAsync_UsesProjectedSplitQueries_WithLinearRowReadsAndZeroExtractedText()
    {
        using var fixture = new TestDatabase();
        var seeded = await SeedBenchmarkCaseAsync(fixture);

        var interceptor = new SqlQueryMetricsInterceptor();
        await using var db = fixture.CreateContext(interceptor);

        var detail = await CaseEndpoints.BuildCaseDetailAsync(db, seeded.CaseId, CancellationToken.None);

        Assert.NotNull(detail);
        Assert.Equal(seeded.CaseId, detail.Id);
        Assert.Equal("Benchmark 4-Doc Case", detail.Title);
        Assert.Equal("insurance.claim", detail.ScenarioId);
        Assert.Equal("v1", detail.ScenarioVersion);
        Assert.Equal(ProcessingStatus.Completed.ToString(), detail.ProcessingStatus);
        Assert.Equal(RuleOutcome.Mismatch.ToString(), detail.EvaluationOutcome);
        Assert.Equal(ReviewDecision.Pending.ToString(), detail.ReviewDecision);

        // Linear SQL row reads: 1 case + 4 docs + 30 evidences + 10 rules + 5 revisions = 50 rows.
        Assert.True(
            interceptor.SelectRowsRead <= 50,
            $"Expected linear row reads (<= 50) but read {interceptor.SelectRowsRead} rows across {interceptor.SelectCommands.Count} SELECT commands.");
        Assert.Equal(50, interceptor.SelectRowsRead);
        Assert.Equal(0, interceptor.ExtractedTextBytesRead);

        // No SQL statement may select ExtractedText or join multiple child collections.
        Assert.All(interceptor.ExecutedSql, sql =>
        {
            Assert.DoesNotContain("ExtractedText", sql, StringComparison.OrdinalIgnoreCase);
            AssertNoMultiCollectionCartesianJoin(sql);
        });

        // Verify Documents projection, metadata, HasOriginalFile, and DisplayOrder ordering.
        Assert.Equal(4, detail.Documents.Count);
        Assert.Equal(["policy_doc.pdf", "adjuster_doc.pdf", "invoice_doc.pdf", "extra_doc.pdf"],
            detail.Documents.Select(d => d.FileName).ToArray());
        Assert.Equal([true, true, true, false],
            detail.Documents.Select(d => d.HasOriginalFile).ToArray());
        Assert.Equal([12, 8, 5, 3], detail.Documents.Select(d => d.PageCount).ToArray());
        Assert.Equal([2, 1, 0, 1], detail.Documents.Select(d => d.OcrPages).ToArray());
        Assert.Equal([1, 0, 0, 2], detail.Documents.Select(d => d.UnreadPages).ToArray());

        // Verify FieldEvidences count and ordering (Role, RowIndex ?? 0, FieldKey).
        Assert.Equal(30, detail.FieldEvidences.Count);
        var expectedEvidenceOrder = detail.FieldEvidences
            .OrderBy(e => e.Role, StringComparer.Ordinal)
            .ThenBy(e => e.RowIndex ?? 0)
            .ThenBy(e => e.FieldKey, StringComparer.Ordinal)
            .Select(e => e.Id)
            .ToList();
        Assert.Equal(expectedEvidenceOrder, detail.FieldEvidences.Select(e => e.Id).ToList());

        // Verify RuleResults count, ordering (RuleId, RowIndex ?? 0), and parsed EvidenceIds.
        Assert.Equal(10, detail.RuleResults.Count);
        var expectedRuleOrder = detail.RuleResults
            .OrderBy(r => r.RuleId, StringComparer.Ordinal)
            .ThenBy(r => r.RowIndex ?? 0)
            .Select(r => r.Id)
            .ToList();
        Assert.Equal(expectedRuleOrder, detail.RuleResults.Select(r => r.Id).ToList());
        Assert.All(detail.RuleResults, r => Assert.Single(r.EvidenceIds));

        // Verify FieldRevisions count and descending RevisedAtUtc ordering.
        Assert.Equal(5, detail.FieldRevisions.Count);
        var expectedRevisionOrder = detail.FieldRevisions
            .OrderByDescending(r => r.RevisedAtUtc)
            .Select(r => r.Id)
            .ToList();
        Assert.Equal(expectedRevisionOrder, detail.FieldRevisions.Select(r => r.Id).ToList());
    }

    [Fact]
    public async Task BuildCaseDetailAsync_ReturnsNullForMissingCase_AndPreservesMissingDocumentFallbacks()
    {
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        await using (var pragma = conn.CreateCommand())
        {
            pragma.CommandText = "PRAGMA foreign_keys = OFF;";
            await pragma.ExecuteNonQueryAsync();
        }

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(conn)
            .Options;

        await using var db = new AppDbContext(options);
        await db.Database.EnsureCreatedAsync();

        Assert.Null(await CaseEndpoints.BuildCaseDetailAsync(db, Guid.NewGuid(), CancellationToken.None));

        var missingDocId = Guid.NewGuid();
        var reviewCase = new ReviewCase
        {
            Title = "Orphaned Doc Case",
            ScenarioId = "insurance.claim",
            ScenarioVersion = "v1"
        };
        db.Cases.Add(reviewCase);
        db.CaseDocuments.Add(new CaseDocument
        {
            CaseId = reviewCase.Id,
            DocumentId = missingDocId,
            Role = "policy",
            DisplayOrder = 1
        });
        await db.SaveChangesAsync();

        var detail = await CaseEndpoints.BuildCaseDetailAsync(db, reviewCase.Id, CancellationToken.None);

        Assert.NotNull(detail);
        var doc = Assert.Single(detail.Documents);
        Assert.Equal(missingDocId, doc.DocumentId);
        Assert.Equal("(missing)", doc.FileName);
        Assert.Equal(0, doc.PageCount);
        Assert.Equal(0, doc.OcrPages);
        Assert.Equal(0, doc.UnreadPages);
        Assert.False(doc.HasOriginalFile);
    }

    [Fact]
    public async Task CorrectFieldAndReevaluateAsync_UsesSplitQueries_ZeroDocumentQueries_AndLinearRowReads()
    {
        using var fixture = new TestDatabase();
        var seeded = await SeedBenchmarkCaseAsync(fixture);
        var registry = LoadRepoRegistry();

        var interceptor = new SqlQueryMetricsInterceptor();
        await using var db = fixture.CreateContext(interceptor);
        var workflow = CreateWorkflow(db, registry, []);

        var corrected = await workflow.CorrectFieldAndReevaluateAsync(
            seeded.CaseId,
            seeded.InvoiceEvidenceId,
            newRawValue: "92.000 TL",
            newUnit: null,
            newCurrency: "TRY",
            actor: "claims_expert",
            reason: "Adjusted after audit");

        // Linear SELECT row reads: 1 case + 30 evidences + 10 rules + 5 revisions = 46 rows (<= 50).
        Assert.True(
            interceptor.SelectRowsRead <= 50,
            $"Expected linear row reads (<= 50) but read {interceptor.SelectRowsRead} rows.");
        Assert.Equal(46, interceptor.SelectRowsRead);
        Assert.Equal(0, interceptor.ExtractedTextBytesRead);

        // Zero queries against insurance_documents or case_documents, and no multi-collection Cartesian joins.
        Assert.All(interceptor.ExecutedSql, sql =>
        {
            Assert.DoesNotContain("insurance_documents", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("case_documents", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ExtractedText", sql, StringComparison.OrdinalIgnoreCase);
            AssertNoMultiCollectionCartesianJoin(sql);
        });

        // Verify incremental re-evaluation and persisted revision history.
        var limitRule = corrected.RuleResults.Single(r => r.RuleId == "invoice_vs_policy_limit");
        var adjusterRule = corrected.RuleResults.Single(r => r.RuleId == "invoice_vs_adjuster_amount");
        Assert.Equal(RuleOutcome.Pass, limitRule.Outcome);
        Assert.Equal(-8000m, limitRule.Difference);
        Assert.Equal(RuleOutcome.Mismatch, adjusterRule.Outcome);
        Assert.Equal(2000m, adjusterRule.Difference);
        Assert.Equal(6, corrected.FieldRevisions.Count);

        await using var verifyDb = fixture.CreateContext();
        var persistedRevisions = await verifyDb.CaseFieldRevisions
            .AsNoTracking()
            .Where(r => r.CaseId == seeded.CaseId)
            .ToListAsync();
        Assert.Equal(6, persistedRevisions.Count);
        Assert.Contains(persistedRevisions, r => r.NewRawValue == "92.000 TL" && r.Reason == "Adjusted after audit");
    }

    [Fact]
    public async Task AnalyzeCaseAsync_UsesSplitQueries_OnReanalysis_AndSuppliesFullExtractedText()
    {
        using var fixture = new TestDatabase();
        var seeded = await SeedBenchmarkCaseAsync(fixture);
        var registry = LoadRepoRegistry();

        var localReplies = new[]
        {
            """
            {
              "fields": [
                { "key": "policy_number", "rawValue": "MSG-2026-K-100500", "pageNumber": 1 },
                { "key": "coverage_limit", "rawValue": "100.000 TL", "currency": "TRY", "pageNumber": 1 }
              ]
            }
            """,
            """
            {
              "fields": [
                { "key": "policy_number", "rawValue": "MSG-2026-K-100500", "pageNumber": 1 },
                { "key": "approved_amount", "rawValue": "90.000 TL", "currency": "TRY", "pageNumber": 1 }
              ]
            }
            """,
            """
            {
              "fields": [
                { "key": "policy_number", "rawValue": "MSG-2026-K-100500", "pageNumber": 1 },
                { "key": "invoice_amount", "rawValue": "85.000 TL", "currency": "TRY", "pageNumber": 1 }
              ]
            }
            """
        };

        var capturedPrompts = new List<string>();
        var interceptor = new SqlQueryMetricsInterceptor();
        await using var db = fixture.CreateContext(interceptor);
        var workflow = CreateWorkflow(db, registry, localReplies, capturedPrompts);

        var analyzed = await workflow.AnalyzeCaseAsync(seeded.CaseId, actor: "reanalyzer");

        // Linear SELECT row reads on re-analysis: 1 case + 4 docs + 30 prior evidences + 10 prior rules = 45 rows.
        Assert.True(
            interceptor.SelectRowsRead <= 50,
            $"Expected linear row reads (<= 50) on re-analysis but read {interceptor.SelectRowsRead} rows.");
        Assert.Equal(45, interceptor.SelectRowsRead);

        // No single SQL command joins multiple child collections.
        Assert.All(interceptor.ExecutedSql, AssertNoMultiCollectionCartesianJoin);

        // Full ExtractedText for each role document was supplied to ExtractRoleEvidencesAsync.
        Assert.Equal(3, capturedPrompts.Count);
        Assert.Contains("POLICY_TEXT_MARKER", capturedPrompts[0]);
        Assert.Contains("ADJUSTER_TEXT_MARKER", capturedPrompts[1]);
        Assert.Contains("INVOICE_TEXT_MARKER", capturedPrompts[2]);

        // Prior 30 evidences and 10 rules were cleanly replaced.
        Assert.Equal(ProcessingStatus.Completed, analyzed.ProcessingStatus);
        Assert.Equal(RuleOutcome.Pass, analyzed.EvaluationOutcome);
        Assert.Equal(6, analyzed.FieldEvidences.Count);
        Assert.True(analyzed.RuleResults.Count < 10);
    }

    [Fact]
    public void CaseDetailAndWorkflowQueries_TranslateToValidNpgsqlSql_WithoutExtractedTextOnDetail()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=mes_localllm_test;Username=test;Password=test")
            .Options;

        using var db = new AppDbContext(options);
        var id = Guid.NewGuid();

        var caseHeaderSql = db.Cases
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
            .ToQueryString();

        var documentsSql = (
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
            .ToQueryString();

        var evidencesSql = db.CaseFieldEvidences
            .AsNoTracking()
            .Where(e => e.CaseId == id)
            .OrderBy(e => e.Role)
            .ThenBy(e => e.RowIndex ?? 0)
            .ThenBy(e => e.FieldKey)
            .ToQueryString();

        var rulesSql = db.CaseRuleResults
            .AsNoTracking()
            .Where(r => r.CaseId == id)
            .OrderBy(r => r.RuleId)
            .ThenBy(r => r.RowIndex ?? 0)
            .ToQueryString();

        var revisionsSql = db.CaseFieldRevisions
            .AsNoTracking()
            .Where(rev => rev.CaseId == id)
            .ToQueryString();

        var analyzeSql = db.Cases
            .AsSplitQuery()
            .Include(c => c.Documents.OrderBy(d => d.DisplayOrder))
            .ThenInclude(cd => cd.Document)
            .Include(c => c.FieldEvidences)
            .Include(c => c.RuleResults)
            .Where(c => c.Id == id)
            .ToQueryString();

        var correctSql = db.Cases
            .AsSplitQuery()
            .Include(c => c.FieldEvidences)
            .Include(c => c.RuleResults)
            .Include(c => c.FieldRevisions)
            .Where(c => c.Id == id)
            .ToQueryString();

        Assert.NotEmpty(caseHeaderSql);
        Assert.NotEmpty(documentsSql);
        Assert.NotEmpty(evidencesSql);
        Assert.NotEmpty(rulesSql);
        Assert.NotEmpty(revisionsSql);
        Assert.NotEmpty(analyzeSql);
        Assert.NotEmpty(correctSql);

        Assert.DoesNotContain("ExtractedText", documentsSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("LEFT JOIN", documentsSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("EXISTS", documentsSql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("insurance_documents", correctSql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("case_documents", correctSql, StringComparison.OrdinalIgnoreCase);
    }

    private static void AssertNoMultiCollectionCartesianJoin(string sql)
    {
        var childTables = new[]
        {
            "case_documents",
            "case_field_evidences",
            "case_rule_results",
            "case_field_revisions"
        };

        var referencedCount = childTables.Count(t => sql.Contains(t, StringComparison.OrdinalIgnoreCase));
        Assert.True(
            referencedCount <= 1,
            $"Detected multi-collection Cartesian join referencing {referencedCount} child tables in one SQL command:\n{sql}");
    }

    private sealed record SeededBenchmarkCase(Guid CaseId, Guid InvoiceEvidenceId);

    private static async Task<SeededBenchmarkCase> SeedBenchmarkCaseAsync(TestDatabase fixture)
    {
        await using var db = fixture.CreateContext();

        var policyDoc = CreateLargeDoc("policy_doc.pdf", "POLICY_TEXT_MARKER ", 12, 2, 1, "h-bench-1");
        var adjusterDoc = CreateLargeDoc("adjuster_doc.pdf", "ADJUSTER_TEXT_MARKER ", 8, 1, 0, "h-bench-2");
        var invoiceDoc = CreateLargeDoc("invoice_doc.pdf", "INVOICE_TEXT_MARKER ", 5, 0, 0, "h-bench-3");
        var extraDoc = CreateLargeDoc("extra_doc.pdf", "EXTRA_TEXT_MARKER ", 3, 1, 2, "h-bench-4");
        db.Documents.AddRange(policyDoc, adjusterDoc, invoiceDoc, extraDoc);

        // Store PDF files for 3 of the 4 documents to verify HasOriginalFile true/false.
        db.DocumentFiles.AddRange(
            new DocumentFile { DocumentId = policyDoc.Id, Content = [0x25, 0x50, 0x44, 0x46] },
            new DocumentFile { DocumentId = adjusterDoc.Id, Content = [0x25, 0x50, 0x44, 0x46] },
            new DocumentFile { DocumentId = invoiceDoc.Id, Content = [0x25, 0x50, 0x44, 0x46] });

        var baseTime = new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);
        var reviewCase = new ReviewCase
        {
            Title = "Benchmark 4-Doc Case",
            ScenarioId = "insurance.claim",
            ScenarioVersion = "v1",
            ProcessingStatus = ProcessingStatus.Completed,
            EvaluationOutcome = RuleOutcome.Mismatch,
            ReviewDecision = ReviewDecision.Pending,
            CreatedBy = "benchmark_user",
            CreatedAtUtc = baseTime,
            AnalyzedAtUtc = baseTime.AddMinutes(5),
            Documents =
            [
                new CaseDocument { DocumentId = extraDoc.Id, Role = "supplement", DisplayOrder = 4, AttachedAtUtc = baseTime.AddMinutes(4) },
                new CaseDocument { DocumentId = policyDoc.Id, Role = "policy", DisplayOrder = 1, AttachedAtUtc = baseTime.AddMinutes(1) },
                new CaseDocument { DocumentId = invoiceDoc.Id, Role = "repair_invoice", DisplayOrder = 3, AttachedAtUtc = baseTime.AddMinutes(3) },
                new CaseDocument { DocumentId = adjusterDoc.Id, Role = "adjuster_report", DisplayOrder = 2, AttachedAtUtc = baseTime.AddMinutes(2) }
            ]
        };

        var invoiceEvidence = new CaseFieldEvidence
        {
            CaseId = reviewCase.Id,
            DocumentId = invoiceDoc.Id,
            Role = "repair_invoice",
            FieldKey = "invoice_amount",
            RawValue = "112.000 TL",
            NormalizedText = "112.000 TL",
            NormalizedNumber = 112000m,
            Currency = "TRY",
            PageNumber = 1
        };

        // 6 core scenario evidences + 24 extra evidences = 30 total.
        reviewCase.FieldEvidences.AddRange(
        [
            new CaseFieldEvidence
            {
                CaseId = reviewCase.Id, DocumentId = policyDoc.Id, Role = "policy",
                FieldKey = "policy_number", RawValue = "MSG-2026-K-100500", NormalizedText = "MSG-2026-K-100500"
            },
            new CaseFieldEvidence
            {
                CaseId = reviewCase.Id, DocumentId = policyDoc.Id, Role = "policy",
                FieldKey = "coverage_limit", RawValue = "100.000 TL", NormalizedText = "100.000 TL", NormalizedNumber = 100000m, Currency = "TRY"
            },
            new CaseFieldEvidence
            {
                CaseId = reviewCase.Id, DocumentId = adjusterDoc.Id, Role = "adjuster_report",
                FieldKey = "policy_number", RawValue = "MSG-2026-K-100500", NormalizedText = "MSG-2026-K-100500"
            },
            new CaseFieldEvidence
            {
                CaseId = reviewCase.Id, DocumentId = adjusterDoc.Id, Role = "adjuster_report",
                FieldKey = "approved_amount", RawValue = "90.000 TL", NormalizedText = "90.000 TL", NormalizedNumber = 90000m, Currency = "TRY"
            },
            new CaseFieldEvidence
            {
                CaseId = reviewCase.Id, DocumentId = invoiceDoc.Id, Role = "repair_invoice",
                FieldKey = "policy_number", RawValue = "MSG-2026-K-100500", NormalizedText = "MSG-2026-K-100500"
            },
            invoiceEvidence
        ]);

        for (var i = 0; i < 24; i++)
        {
            reviewCase.FieldEvidences.Add(new CaseFieldEvidence
            {
                CaseId = reviewCase.Id,
                DocumentId = extraDoc.Id,
                Role = i % 2 == 0 ? "supplement" : "adjuster_report",
                FieldKey = $"extra_field_{i:00}",
                RowIndex = (i % 5) + 1,
                RawValue = $"val_{i}",
                NormalizedText = $"VAL_{i}",
                PageNumber = 1
            });
        }

        // 10 rule results (including the real scenario rule IDs so CorrectFieldAndReevaluateAsync updates them).
        var realRules = ScenarioRuleEngine.Evaluate(reviewCase.Id, LoadRepoRegistry().GetScenario("insurance.claim", "v1")!, reviewCase.FieldEvidences);
        foreach (var rr in realRules)
        {
            rr.EvidenceIdsJson = $"[\"{invoiceEvidence.Id}\"]";
            reviewCase.RuleResults.Add(rr);
        }

        for (var i = reviewCase.RuleResults.Count; i < 10; i++)
        {
            reviewCase.RuleResults.Add(new CaseRuleResult
            {
                CaseId = reviewCase.Id,
                RuleId = $"synthetic_rule_{i:00}",
                RuleTitle = $"Synthetic Rule {i}",
                ScenarioVersion = "v1",
                RowIndex = i,
                Outcome = RuleOutcome.Pass,
                Message = "OK",
                EvidenceIdsJson = $"[\"{invoiceEvidence.Id}\"]",
                EvaluatedAtUtc = baseTime.AddMinutes(i)
            });
        }

        // 5 revisions inserted out of chronological order to verify descending ordering.
        int[] minuteOffsets = [10, 40, 20, 50, 30];
        for (var i = 0; i < minuteOffsets.Length; i++)
        {
            reviewCase.FieldRevisions.Add(new CaseFieldRevision
            {
                CaseId = reviewCase.Id,
                FieldEvidenceId = invoiceEvidence.Id,
                FieldKey = "invoice_amount",
                OldRawValue = $"{100 + i}.000 TL",
                NewRawValue = $"{101 + i}.000 TL",
                Actor = "reviewer",
                Reason = $"Revision {i}",
                ScenarioVersion = "v1",
                RevisedAtUtc = baseTime.AddMinutes(minuteOffsets[i])
            });
        }

        db.Cases.Add(reviewCase);
        await db.SaveChangesAsync();

        return new SeededBenchmarkCase(reviewCase.Id, invoiceEvidence.Id);
    }

    private static InsuranceDocument CreateLargeDoc(
        string fileName,
        string prefix,
        int pageCount,
        int ocrPages,
        int unreadPages,
        string sha)
    {
        var padLength = Math.Max(0, DocumentTextLength - prefix.Length);
        return new InsuranceDocument
        {
            FileName = fileName,
            Sha256Hash = sha,
            ExtractedText = prefix + new string('X', padLength),
            PageCount = pageCount,
            OcrPages = ocrPages,
            UnreadPages = unreadPages,
            Status = ProcessingStatus.Completed
        };
    }

    private static ScenarioCaseWorkflow CreateWorkflow(
        AppDbContext db,
        IScenarioRegistry registry,
        string[] localReplies,
        List<string>? capturedPrompts = null)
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
            new FakeClientFactory(new ScriptedChatClient(localReplies, capturedPrompts)),
            NullLogger<ScenarioCaseWorkflow>.Instance);
    }

    private sealed class SqlQueryMetricsInterceptor : DbCommandInterceptor
    {
        private readonly List<string> _executedSql = [];
        private readonly List<string> _selectCommands = [];

        public IReadOnlyList<string> ExecutedSql => _executedSql;
        public IReadOnlyList<string> SelectCommands => _selectCommands;
        public int SelectRowsRead { get; private set; }
        public long ExtractedTextBytesRead { get; private set; }

        public override DbDataReader ReaderExecuted(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result)
        {
            RecordCommand(command.CommandText);
            return IsSelect(command.CommandText)
                ? new CountingDbDataReader(result, OnRowRead)
                : result;
        }

        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            RecordCommand(command.CommandText);
            DbDataReader wrapped = IsSelect(command.CommandText)
                ? new CountingDbDataReader(result, OnRowRead)
                : result;
            return ValueTask.FromResult(wrapped);
        }

        public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
        {
            RecordCommand(command.CommandText);
            return result;
        }

        public override ValueTask<int> NonQueryExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            int result,
            CancellationToken cancellationToken = default)
        {
            RecordCommand(command.CommandText);
            return ValueTask.FromResult(result);
        }

        private void RecordCommand(string sql)
        {
            _executedSql.Add(sql);
            if (IsSelect(sql))
            {
                _selectCommands.Add(sql);
            }
        }

        private static bool IsSelect(string sql) =>
            sql.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase);

        private void OnRowRead(DbDataReader reader)
        {
            SelectRowsRead++;
            for (var i = 0; i < reader.FieldCount; i++)
            {
                if (reader.GetName(i).Contains("ExtractedText", StringComparison.OrdinalIgnoreCase) &&
                    !reader.IsDBNull(i))
                {
                    var text = reader.GetString(i);
                    ExtractedTextBytesRead += Encoding.UTF8.GetByteCount(text);
                }
            }
        }
    }

    private sealed class CountingDbDataReader(DbDataReader inner, Action<DbDataReader> onRowRead) : DbDataReader
    {
        public override bool Read()
        {
            if (!inner.Read())
            {
                return false;
            }

            onRowRead(inner);
            return true;
        }

        public override async Task<bool> ReadAsync(CancellationToken cancellationToken)
        {
            if (!await inner.ReadAsync(cancellationToken))
            {
                return false;
            }

            onRowRead(inner);
            return true;
        }

        public override int FieldCount => inner.FieldCount;
        public override object this[int ordinal] => inner[ordinal];
        public override object this[string name] => inner[name];
        public override int RecordsAffected => inner.RecordsAffected;
        public override bool HasRows => inner.HasRows;
        public override bool IsClosed => inner.IsClosed;
        public override int Depth => inner.Depth;
        public override bool GetBoolean(int ordinal) => inner.GetBoolean(ordinal);
        public override byte GetByte(int ordinal) => inner.GetByte(ordinal);
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => inner.GetBytes(ordinal, dataOffset, buffer, bufferOffset, length);
        public override char GetChar(int ordinal) => inner.GetChar(ordinal);
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => inner.GetChars(ordinal, dataOffset, buffer, bufferOffset, length);
        public override string GetDataTypeName(int ordinal) => inner.GetDataTypeName(ordinal);
        public override DateTime GetDateTime(int ordinal) => inner.GetDateTime(ordinal);
        public override decimal GetDecimal(int ordinal) => inner.GetDecimal(ordinal);
        public override double GetDouble(int ordinal) => inner.GetDouble(ordinal);
        public override Type GetFieldType(int ordinal) => inner.GetFieldType(ordinal);
        public override float GetFloat(int ordinal) => inner.GetFloat(ordinal);
        public override Guid GetGuid(int ordinal) => inner.GetGuid(ordinal);
        public override short GetInt16(int ordinal) => inner.GetInt16(ordinal);
        public override int GetInt32(int ordinal) => inner.GetInt32(ordinal);
        public override long GetInt64(int ordinal) => inner.GetInt64(ordinal);
        public override string GetName(int ordinal) => inner.GetName(ordinal);
        public override int GetOrdinal(string name) => inner.GetOrdinal(name);
        public override string GetString(int ordinal) => inner.GetString(ordinal);
        public override object GetValue(int ordinal) => inner.GetValue(ordinal);
        public override int GetValues(object[] values) => inner.GetValues(values);
        public override T GetFieldValue<T>(int ordinal) => inner.GetFieldValue<T>(ordinal);
        public override Task<T> GetFieldValueAsync<T>(int ordinal, CancellationToken cancellationToken) => inner.GetFieldValueAsync<T>(ordinal, cancellationToken);
        public override bool IsDBNull(int ordinal) => inner.IsDBNull(ordinal);
        public override Task<bool> IsDBNullAsync(int ordinal, CancellationToken cancellationToken) => inner.IsDBNullAsync(ordinal, cancellationToken);
        public override bool NextResult() => inner.NextResult();
        public override Task<bool> NextResultAsync(CancellationToken cancellationToken) => inner.NextResultAsync(cancellationToken);
        public override IEnumerator GetEnumerator() => inner.GetEnumerator();
        public override void Close() => inner.Close();
        public override ValueTask DisposeAsync() => inner.DisposeAsync();
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class FixedSettingsService(SystemSettings settings) : ISettingsService
    {
        public Task<SystemSettings> GetSettingsAsync(CancellationToken cancellationToken = default) => Task.FromResult(settings);
        public Task<SystemSettings> UpdateSettingsAsync(SystemSettings updated, CancellationToken cancellationToken = default) => Task.FromResult(updated);
    }

    private sealed class FakeClientFactory(IChatClient local) : ILlmChatClientFactory
    {
        public IChatClient CreateLocalClient(SystemSettings settings) => local;
        public IChatClient CreateFrontierClient(SystemSettings settings) =>
            throw new InvalidOperationException("Frontier client must never be called.");
    }

    private sealed class ScriptedChatClient(IEnumerable<string> replies, List<string>? capturedPrompts) : IChatClient
    {
        private readonly Queue<string> _replies = new(replies);

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            if (capturedPrompts is not null)
            {
                capturedPrompts.Add(string.Join("\n", messages.Select(m => m.Text)));
            }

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
