using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MesLocalLlm.Agents;
using MesLocalLlm.Agents.Clients;
using MesLocalLlm.Agents.Models;
using MesLocalLlm.Agents.Workflows;
using MesLocalLlm.Core;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Core.Scenarios;
using MesLocalLlm.Infrastructure.Scenarios;
using MesLocalLlm.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MesLocalLlm.Tests;

public sealed class BoundedParallelWorkflowTests
{
    [Theory]
    [InlineData(-10, 1)]
    [InlineData(-1, 1)]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(3, 3)]
    [InlineData(6, 6)]
    public void LlmConcurrencyOptions_ClampsValuesBelowOneToOne(int configured, int expectedEffective)
    {
        var options = new LlmConcurrencyOptions { MaxConcurrentCalls = configured };
        Assert.Equal(expectedEffective, options.EffectiveMaxConcurrentCalls);
    }

    [Fact]
    public void AddInsuranceAgents_BindsMaxConcurrentCallsFromConfiguration_AndDefaultsToThree()
    {
        var configuredServices = new ServiceCollection();
        var config = new DictionaryConfiguration(new Dictionary<string, string?>
        {
            ["Llm:MaxConcurrentCalls"] = "5"
        });
        configuredServices.AddInsuranceAgents(config);
        using var configuredProvider = configuredServices.BuildServiceProvider();
        var configuredOptions = configuredProvider.GetRequiredService<IOptions<LlmConcurrencyOptions>>().Value;
        Assert.Equal(5, configuredOptions.MaxConcurrentCalls);
        Assert.Equal(5, configuredOptions.EffectiveMaxConcurrentCalls);

        var invalidServices = new ServiceCollection();
        var invalidConfig = new DictionaryConfiguration(new Dictionary<string, string?>
        {
            ["Llm:MaxConcurrentCalls"] = "0"
        });
        invalidServices.AddInsuranceAgents(invalidConfig);
        using var invalidProvider = invalidServices.BuildServiceProvider();
        var invalidOptions = invalidProvider.GetRequiredService<IOptions<LlmConcurrencyOptions>>().Value;
        Assert.Equal(0, invalidOptions.MaxConcurrentCalls);
        Assert.Equal(1, invalidOptions.EffectiveMaxConcurrentCalls);

        var defaultServices = new ServiceCollection();
        defaultServices.AddInsuranceAgents();
        using var defaultProvider = defaultServices.BuildServiceProvider();
        var defaultOptions = defaultProvider.GetRequiredService<IOptions<LlmConcurrencyOptions>>().Value;
        Assert.Equal(LlmConcurrencyOptions.DefaultMaxConcurrentCalls, defaultOptions.MaxConcurrentCalls);
        Assert.Equal(3, defaultOptions.EffectiveMaxConcurrentCalls);
    }

    [Fact]
    public async Task InsuranceDocumentWorkflow_ParallelChunkAudits_RespectConcurrencyCap_AndRunFasterThanSequential()
    {
        var fullText = BuildMultiChunkPolicyText(pageCount: 25);
        var chunks = DocumentChunker.SplitByPages(fullText, DocumentChecks.MaxModelCharacters);
        Assert.True(chunks.Count >= 4, $"Expected at least 4 chunks, got {chunks.Count}.");

        const int simulatedLatencyMs = 120;

        // Sequential run (limit = 1)
        var seqClient = new DelayedChunkAuditClient(
            delayByChunkIndex: _ => simulatedLatencyMs,
            failChunkIndex: null);
        var swSeq = Stopwatch.StartNew();
        var seqResult = await RunInsuranceWorkflowAsync(fullText, chunks.Count, maxConcurrentCalls: 1, seqClient);
        swSeq.Stop();

        // Bounded parallel run (limit = 3)
        var parClient = new DelayedChunkAuditClient(
            delayByChunkIndex: _ => simulatedLatencyMs,
            failChunkIndex: null);
        var swPar = Stopwatch.StartNew();
        var parResult = await RunInsuranceWorkflowAsync(fullText, chunks.Count, maxConcurrentCalls: 3, parClient);
        swPar.Stop();

        Assert.Equal(ProcessingStatus.Completed, seqResult.Status);
        Assert.Equal(ProcessingStatus.Completed, parResult.Status);
        Assert.Equal(1, seqClient.MaxObservedAuditConcurrency);
        Assert.InRange(parClient.MaxObservedAuditConcurrency, 2, 3);
        Assert.Equal(chunks.Count, parClient.AuditCallsCompleted);
        Assert.True(
            swPar.ElapsedMilliseconds < swSeq.ElapsedMilliseconds,
            $"Expected parallel run ({swPar.ElapsedMilliseconds}ms) to be faster than sequential ({swSeq.ElapsedMilliseconds}ms).");

        // Identical verdicts and findings
        Assert.Equal(seqResult.ComplianceStatus, parResult.ComplianceStatus);
        Assert.Equal(seqResult.RiskLevel, parResult.RiskLevel);
        Assert.Equal(seqResult.FindingsJson, parResult.FindingsJson);
    }

    [Fact]
    public async Task InsuranceDocumentWorkflow_OutOfOrderChunkCompletion_PreservesDeterministicOrderSummaryAndAuditRaw()
    {
        var fullText = BuildMultiChunkPolicyText(pageCount: 20);
        var chunks = DocumentChunker.SplitByPages(fullText, DocumentChecks.MaxModelCharacters);
        Assert.True(chunks.Count >= 3, $"Expected at least 3 chunks, got {chunks.Count}.");

        // Force reverse completion order: chunk 1 is slowest, last chunk is fastest.
        var completionOrder = new ConcurrentQueue<int>();
        var localClient = new DelayedChunkAuditClient(
            delayByChunkIndex: chunkIdx => (chunks.Count - chunkIdx + 1) * 55,
            failChunkIndex: null,
            emptyClassifierSummary: true,
            onChunkCompleted: chunkIdx => completionOrder.Enqueue(chunkIdx));

        string? capturedFrontierPrompt = null;
        var frontierClient = new CallbackChatClient((messages, _) =>
        {
            capturedFrontierPrompt = string.Join("\n", messages.Select(m => m.Text));
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, """
                {
                  "deepAssessment": "Reviewed final audit payload.",
                  "recommendedAction": "Verify addendum signature.",
                  "adjustedRiskLevel": "High"
                }
                """)));
        });

        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();

        var doc = new InsuranceDocument
        {
            FileName = "ordered_policy.pdf",
            Sha256Hash = "hash-ordered-chunks",
            ExtractedText = fullText,
            PageCount = 20,
            Status = ProcessingStatus.Queued
        };
        db.Documents.Add(doc);
        await db.SaveChangesAsync();

        var settings = new SystemSettings
        {
            Id = 1,
            LocalLlmEndpoint = "http://localhost:11434/v1",
            LocalLlmModel = "mesguard-insurance-lora",
            FrontierEnabled = true,
            FrontierEndpoint = "https://api.openai.com/v1",
            FrontierModel = "gpt-4o",
            FrontierApiKey = "test-key-12345678",
            DefaultEgressPolicy = DataEgressPolicy.AllowFrontier
        };

        var workflow = new InsuranceDocumentWorkflow(
            db,
            new FixedSettingsService(settings),
            new TurkishPiiRedactor(),
            new FakeClientFactory(localClient, frontierClient),
            NullLogger<InsuranceDocumentWorkflow>.Instance,
            Options.Create(new LlmConcurrencyOptions { MaxConcurrentCalls = 4 }));

        var processed = await workflow.ProcessDocumentAsync(
            doc,
            requestFrontierEscalation: true,
            overridePolicy: DataEgressPolicy.AllowFrontier);

        Assert.Equal(ProcessingStatus.Completed, processed.Status);

        // Verify chunks actually completed out of order (last chunk finished before chunk 1).
        var completedList = completionOrder.ToList();
        Assert.Equal(chunks.Count, completedList.Count);
        Assert.True(completedList.IndexOf(chunks.Count) < completedList.IndexOf(1));

        // 1. mergedFindings must be in exact chunk order (Chunk 1, Chunk 2, ..., Chunk N).
        var findings = JsonSerializer.Deserialize<List<string>>(processed.FindingsJson) ?? [];
        var chunkFindings = findings.Where(f => f.Contains("Chunk-", StringComparison.Ordinal)).ToList();
        Assert.Equal(chunks.Count, chunkFindings.Count);
        for (var i = 0; i < chunks.Count; i++)
        {
            Assert.Contains($"Chunk-{i + 1}-Finding", chunkFindings[i]);
        }

        // 2. firstAuditSummary must come from Chunk 1 (since classifier summary was empty).
        Assert.Equal("Audit summary for chunk 1.", processed.Summary);

        // 3. AgentSteps must have exact deterministic StepOrder: 1 (Classifier), 2..N+1 (Chunks), N+2 (Frontier).
        var steps = await db.AgentSteps
            .Where(s => s.InsuranceDocumentId == doc.Id)
            .OrderBy(s => s.StepOrder)
            .ToListAsync();

        Assert.Equal(chunks.Count + 2, steps.Count);
        Assert.Equal(1, steps[0].StepOrder);
        Assert.Equal("LocalClassifierAgent", steps[0].AgentName);

        for (var i = 0; i < chunks.Count; i++)
        {
            var chunkStep = steps[i + 1];
            Assert.Equal(2 + i, chunkStep.StepOrder);
            Assert.Equal("LocalComplianceAuditorAgent", chunkStep.AgentName);
            Assert.Contains($"Chunk-{i + 1}-Finding", chunkStep.OutputJson);
            Assert.True(chunkStep.Succeeded);
            Assert.True(chunkStep.OutputValid);
        }

        var frontierStep = steps[^1];
        Assert.Equal(chunks.Count + 2, frontierStep.StepOrder);
        Assert.Equal("FrontierSpecialistAgent", frontierStep.AgentName);
        Assert.True(frontierStep.Succeeded);

        // 4. auditRaw passed to Frontier must be the FINAL chunk's output (Chunk N).
        Assert.NotNull(capturedFrontierPrompt);
        Assert.Contains($"Chunk-{chunks.Count}-Finding", capturedFrontierPrompt);
        Assert.DoesNotContain("Chunk-1-Finding", capturedFrontierPrompt);
    }

    [Fact]
    public async Task InsuranceDocumentWorkflow_FailingChunkInParallel_RecordsFailedStepAndMarksDocumentFailed()
    {
        var fullText = BuildMultiChunkPolicyText(pageCount: 20);
        var chunks = DocumentChunker.SplitByPages(fullText, DocumentChecks.MaxModelCharacters);
        Assert.True(chunks.Count >= 3);

        const int failingChunkIndex = 2; // 1-based chunk index => StepOrder = 2 + (2 - 1) = 3
        var client = new DelayedChunkAuditClient(
            delayByChunkIndex: _ => 40,
            failChunkIndex: failingChunkIndex);

        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();

        var doc = new InsuranceDocument
        {
            FileName = "failing_chunk_policy.pdf",
            Sha256Hash = "hash-failing-chunk",
            ExtractedText = fullText,
            PageCount = 20,
            Status = ProcessingStatus.Queued
        };
        db.Documents.Add(doc);
        await db.SaveChangesAsync();

        var settings = new SystemSettings
        {
            Id = 1,
            LocalLlmEndpoint = "http://localhost:11434/v1",
            LocalLlmModel = "mesguard-insurance-lora",
            DefaultEgressPolicy = DataEgressPolicy.LocalOnly
        };

        var workflow = new InsuranceDocumentWorkflow(
            db,
            new FixedSettingsService(settings),
            new TurkishPiiRedactor(),
            new FakeClientFactory(client, null),
            NullLogger<InsuranceDocumentWorkflow>.Instance,
            Options.Create(new LlmConcurrencyOptions { MaxConcurrentCalls = 3 }));

        var processed = await workflow.ProcessDocumentAsync(
            doc,
            requestFrontierEscalation: false,
            overridePolicy: DataEgressPolicy.LocalOnly);

        Assert.Equal(ProcessingStatus.Failed, processed.Status);
        Assert.Contains("Simulated chunk 2 failure", processed.Summary);

        var steps = await db.AgentSteps
            .Where(s => s.InsuranceDocumentId == doc.Id)
            .OrderBy(s => s.StepOrder)
            .ToListAsync();

        Assert.Equal(chunks.Count + 1, steps.Count);
        var failedStep = steps.Single(s => s.StepOrder == 2 + (failingChunkIndex - 1));
        Assert.False(failedStep.Succeeded);
        Assert.False(failedStep.OutputValid);
        Assert.Equal("Simulated chunk 2 failure", failedStep.ErrorMessage);

        Assert.All(steps.Where(s => s.StepOrder != failedStep.StepOrder), s => Assert.True(s.Succeeded));

        var failedAudit = await db.AuditLogs
            .FirstOrDefaultAsync(a => a.DocumentId == doc.Id && a.EventType == "WorkflowFailed");
        Assert.NotNull(failedAudit);
    }

    [Fact]
    public async Task InsuranceDocumentWorkflow_InvalidConcurrencyZero_ClampsToOneAndDoesNotDeadlock()
    {
        var fullText = BuildMultiChunkPolicyText(pageCount: 15);
        var chunks = DocumentChunker.SplitByPages(fullText, DocumentChecks.MaxModelCharacters);
        Assert.True(chunks.Count >= 2);

        var client = new DelayedChunkAuditClient(delayByChunkIndex: _ => 20, failChunkIndex: null);
        var processed = await RunInsuranceWorkflowAsync(fullText, chunks.Count, maxConcurrentCalls: 0, client);

        Assert.Equal(ProcessingStatus.Completed, processed.Status);
        Assert.Equal(1, client.MaxObservedAuditConcurrency);
    }

    [Fact]
    public async Task InsuranceDocumentWorkflow_CancellationToken_AbortsConcurrentChunksPromptly()
    {
        var fullText = BuildMultiChunkPolicyText(pageCount: 25);
        var chunks = DocumentChunker.SplitByPages(fullText, DocumentChecks.MaxModelCharacters);
        Assert.True(chunks.Count >= 4);

        using var cts = new CancellationTokenSource();
        var callCount = 0;

        var localClient = new CallbackChatClient(async (messages, ct) =>
        {
            var current = Interlocked.Increment(ref callCount);
            if (current == 1)
            {
                return new ChatResponse(new ChatMessage(ChatRole.Assistant, """
                    { "category": "Policy", "confidence": 0.95, "policyNumber": "MSG-2026-K-770001", "claimNumber": null, "totalAmountTry": 22000, "summary": "Policy." }
                    """));
            }

            if (current == 2)
            {
                // Cancel once chunk execution starts.
                cts.CancelAfter(30);
            }

            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, "{}"));
        });

        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();

        var doc = new InsuranceDocument
        {
            FileName = "cancel_policy.pdf",
            Sha256Hash = "hash-cancel-policy",
            ExtractedText = fullText,
            PageCount = 25,
            Status = ProcessingStatus.Queued
        };
        db.Documents.Add(doc);
        await db.SaveChangesAsync();

        var settings = new SystemSettings
        {
            Id = 1,
            LocalLlmEndpoint = "http://localhost:11434/v1",
            LocalLlmModel = "mesguard-insurance-lora",
            DefaultEgressPolicy = DataEgressPolicy.LocalOnly
        };

        var workflow = new InsuranceDocumentWorkflow(
            db,
            new FixedSettingsService(settings),
            new TurkishPiiRedactor(),
            new FakeClientFactory(localClient, null),
            NullLogger<InsuranceDocumentWorkflow>.Instance,
            Options.Create(new LlmConcurrencyOptions { MaxConcurrentCalls = 2 }));

        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            workflow.ProcessDocumentAsync(doc, requestFrontierEscalation: false, overridePolicy: DataEgressPolicy.LocalOnly, cancellationToken: cts.Token));
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds < 3000, $"Expected prompt cancellation, took {sw.ElapsedMilliseconds}ms.");
    }

    [Fact]
    public async Task ScenarioCaseWorkflow_ParallelDocumentExtractions_RespectConcurrencyCap_AndRunFasterThanSequential()
    {
        var registry = new FileSystemScenarioRegistry(FileSystemScenarioRegistry.ResolveScenariosDirectory(null));
        const int simulatedLatencyMs = 110;

        // Sequential run (limit = 1)
        var seqClient = new DelayedScenarioExtractionClient(_ => simulatedLatencyMs);
        var swSeq = Stopwatch.StartNew();
        var seqCase = await RunLogisticsCaseAsync(registry, maxConcurrentCalls: 1, seqClient);
        swSeq.Stop();

        // Bounded parallel run (limit = 3)
        var parClient = new DelayedScenarioExtractionClient(_ => simulatedLatencyMs);
        var swPar = Stopwatch.StartNew();
        var parCase = await RunLogisticsCaseAsync(registry, maxConcurrentCalls: 3, parClient);
        swPar.Stop();

        Assert.Equal(ProcessingStatus.Completed, seqCase.ProcessingStatus);
        Assert.Equal(ProcessingStatus.Completed, parCase.ProcessingStatus);
        Assert.Equal(1, seqClient.MaxObservedConcurrency);
        Assert.InRange(parClient.MaxObservedConcurrency, 2, 3);
        Assert.Equal(5, parClient.CallsCompleted);
        Assert.True(
            swPar.ElapsedMilliseconds < swSeq.ElapsedMilliseconds,
            $"Expected parallel case analysis ({swPar.ElapsedMilliseconds}ms) to be faster than sequential ({swSeq.ElapsedMilliseconds}ms).");

        // Identical outcomes & rule differences
        Assert.Equal(seqCase.EvaluationOutcome, parCase.EvaluationOutcome);
        Assert.Equal(RuleOutcome.Pass, parCase.EvaluationOutcome);
        Assert.Equal(seqCase.RuleResults.Single().Difference, parCase.RuleResults.Single().Difference);
    }

    [Fact]
    public async Task ScenarioCaseWorkflow_OutOfOrderDocumentCompletion_PreservesDisplayOrderEvidences()
    {
        var registry = new FileSystemScenarioRegistry(FileSystemScenarioRegistry.ResolveScenariosDirectory(null));
        var completionOrder = new ConcurrentQueue<string>();

        // Earlier DisplayOrder documents take longer so later documents finish first.
        var delays = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["s3_dispatch.pdf"] = 200,
            ["s3_receipt_1.pdf"] = 140,
            ["s3_receipt_2.pdf"] = 80,
            ["s3_receipt_3.pdf"] = 40,
            ["s3_receipt_4.pdf"] = 10
        };

        var parClient = new DelayedScenarioExtractionClient(
            delayByFileName: fileName => delays[fileName],
            onCompleted: fileName => completionOrder.Enqueue(fileName));

        var analyzed = await RunLogisticsCaseAsync(registry, maxConcurrentCalls: 5, parClient);

        Assert.Equal(ProcessingStatus.Completed, analyzed.ProcessingStatus);
        Assert.Equal(RuleOutcome.Pass, analyzed.EvaluationOutcome);

        // Verify out-of-order completion occurred.
        var completedFiles = completionOrder.ToList();
        Assert.Equal(5, completedFiles.Count);
        Assert.True(completedFiles.IndexOf("s3_receipt_4.pdf") < completedFiles.IndexOf("s3_dispatch.pdf"));

        // Verify FieldEvidences are grouped in exact DisplayOrder (doc 1, doc 2, doc 3, doc 4, doc 5).
        var expectedDocOrder = analyzed.Documents
            .OrderBy(d => d.DisplayOrder)
            .Select(d => d.DocumentId)
            .ToList();

        var observedDistinctDocOrder = new List<Guid>();
        foreach (var ev in analyzed.FieldEvidences)
        {
            if (observedDistinctDocOrder.Count == 0 || observedDistinctDocOrder[^1] != ev.DocumentId)
            {
                observedDistinctDocOrder.Add(ev.DocumentId);
            }
        }

        Assert.Equal(expectedDocOrder, observedDistinctDocOrder);
    }

    [Fact]
    public async Task ScenarioCaseWorkflow_InvalidConcurrencyNegative_ClampsToOneAndDoesNotDeadlock()
    {
        var registry = new FileSystemScenarioRegistry(FileSystemScenarioRegistry.ResolveScenariosDirectory(null));
        var client = new DelayedScenarioExtractionClient(_ => 20);

        var analyzed = await RunLogisticsCaseAsync(registry, maxConcurrentCalls: -2, client);

        Assert.Equal(ProcessingStatus.Completed, analyzed.ProcessingStatus);
        Assert.Equal(RuleOutcome.Pass, analyzed.EvaluationOutcome);
        Assert.Equal(1, client.MaxObservedConcurrency);
    }

    private static string BuildMultiChunkPolicyText(int pageCount)
    {
        var sb = new StringBuilder();
        sb.AppendLine("MESGUARD SIGORTA A.S. - GENISLETILMIS KASKO POLICESI");
        sb.AppendLine("Police No: MSG-2026-K-770001");
        sb.AppendLine("Teminat Limiti: 1.000.000 TL | Prim Tutari: 22.000 TL");

        for (var page = 2; page <= pageCount; page++)
        {
            sb.AppendLine($"\n--- Page {page} ---");
            sb.AppendLine($"Genel Sartlar Sayfa {page}: " + new string('A', 1300));
        }

        return sb.ToString();
    }

    private static async Task<InsuranceDocument> RunInsuranceWorkflowAsync(
        string fullText,
        int expectedChunks,
        int maxConcurrentCalls,
        IChatClient localClient)
    {
        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();

        var doc = new InsuranceDocument
        {
            FileName = $"policy_{expectedChunks}chunks.pdf",
            Sha256Hash = $"hash-{Guid.NewGuid():N}",
            ExtractedText = fullText,
            PageCount = 25,
            Status = ProcessingStatus.Queued
        };
        db.Documents.Add(doc);
        await db.SaveChangesAsync();

        var settings = new SystemSettings
        {
            Id = 1,
            LocalLlmEndpoint = "http://localhost:11434/v1",
            LocalLlmModel = "mesguard-insurance-lora",
            DefaultEgressPolicy = DataEgressPolicy.LocalOnly
        };

        var workflow = new InsuranceDocumentWorkflow(
            db,
            new FixedSettingsService(settings),
            new TurkishPiiRedactor(),
            new FakeClientFactory(localClient, null),
            NullLogger<InsuranceDocumentWorkflow>.Instance,
            Options.Create(new LlmConcurrencyOptions { MaxConcurrentCalls = maxConcurrentCalls }));

        return await workflow.ProcessDocumentAsync(
            doc,
            requestFrontierEscalation: false,
            overridePolicy: DataEgressPolicy.LocalOnly);
    }

    private static async Task<ReviewCase> RunLogisticsCaseAsync(
        IScenarioRegistry registry,
        int maxConcurrentCalls,
        IChatClient localClient)
    {
        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();

        var d1 = CreateDoc("s3_dispatch.pdf", "SHP-2026-0100 | SKU-550 | 100 | adet", $"d1-{Guid.NewGuid():N}");
        var r1 = CreateDoc("s3_receipt_1.pdf", "SHP-2026-0100 | TSL-001 | SKU-550 | 25 | adet", $"r1-{Guid.NewGuid():N}");
        var r2 = CreateDoc("s3_receipt_2.pdf", "SHP-2026-0100 | TSL-002 | SKU-550 | 25 | adet", $"r2-{Guid.NewGuid():N}");
        var r3 = CreateDoc("s3_receipt_3.pdf", "SHP-2026-0100 | TSL-003 | SKU-550 | 25 | adet", $"r3-{Guid.NewGuid():N}");
        var r4 = CreateDoc("s3_receipt_4.pdf", "SHP-2026-0100 | TSL-004 | SKU-550 | 25 | adet", $"r4-{Guid.NewGuid():N}");
        db.Documents.AddRange(d1, r1, r2, r3, r4);

        var reviewCase = new ReviewCase
        {
            Title = "Parallel Logistics Case",
            ScenarioId = "logistics.delivery",
            ScenarioVersion = "v1",
            Documents =
            [
                new CaseDocument { DocumentId = d1.Id, Role = "dispatch_note", DisplayOrder = 1 },
                new CaseDocument { DocumentId = r1.Id, Role = "delivery_receipt", DisplayOrder = 2 },
                new CaseDocument { DocumentId = r2.Id, Role = "delivery_receipt", DisplayOrder = 3 },
                new CaseDocument { DocumentId = r3.Id, Role = "delivery_receipt", DisplayOrder = 4 },
                new CaseDocument { DocumentId = r4.Id, Role = "delivery_receipt", DisplayOrder = 5 }
            ]
        };
        db.Cases.Add(reviewCase);
        await db.SaveChangesAsync();

        var settings = new SystemSettings
        {
            Id = 1,
            LocalLlmEndpoint = "http://localhost:11434/v1",
            LocalLlmModel = "qwen2.5:3b",
            DefaultEgressPolicy = DataEgressPolicy.LocalOnly
        };

        var workflow = new ScenarioCaseWorkflow(
            db,
            registry,
            new FixedSettingsService(settings),
            new FakeClientFactory(localClient, null),
            NullLogger<ScenarioCaseWorkflow>.Instance,
            Options.Create(new LlmConcurrencyOptions { MaxConcurrentCalls = maxConcurrentCalls }));

        return await workflow.AnalyzeCaseAsync(reviewCase.Id, actor: "analyst");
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

    private sealed class FixedSettingsService(SystemSettings settings) : ISettingsService
    {
        public Task<SystemSettings> GetSettingsAsync(CancellationToken cancellationToken = default) => Task.FromResult(settings);
        public Task<SystemSettings> UpdateSettingsAsync(SystemSettings updated, CancellationToken cancellationToken = default) => Task.FromResult(updated);
    }

    private sealed class FakeClientFactory(IChatClient local, IChatClient? frontier) : ILlmChatClientFactory
    {
        public IChatClient CreateLocalClient(SystemSettings settings) => local;
        public IChatClient CreateFrontierClient(SystemSettings settings) =>
            frontier ?? throw new InvalidOperationException("Frontier client was not configured.");
    }

    private sealed class CallbackChatClient(Func<IEnumerable<ChatMessage>, CancellationToken, Task<ChatResponse>> handler) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) => handler(messages, cancellationToken);

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var r = await GetResponseAsync(messages, options, cancellationToken);
            yield return new ChatResponseUpdate(ChatRole.Assistant, r.Text);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class DelayedChunkAuditClient(
        Func<int, int> delayByChunkIndex,
        int? failChunkIndex,
        bool emptyClassifierSummary = false,
        Action<int>? onChunkCompleted = null) : IChatClient
    {
        private static readonly Regex ChunkIndexRegex = new(@"\(Chunk (\d+) of (\d+)\)", RegexOptions.Compiled);
        private int _activeAuditCalls;
        private int _maxObservedAuditConcurrency;
        private int _auditCallsCompleted;

        public int MaxObservedAuditConcurrency => Volatile.Read(ref _maxObservedAuditConcurrency);
        public int AuditCallsCompleted => Volatile.Read(ref _auditCallsCompleted);

        public async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var combined = string.Join("\n", messages.Select(m => m.Text));
            if (!combined.Contains("Prior Classification JSON:", StringComparison.Ordinal))
            {
                var summaryJson = emptyClassifierSummary ? "\"\"" : "\"Long motor policy.\"";
                return new ChatResponse(new ChatMessage(ChatRole.Assistant, $$"""
                    {
                      "category": "Policy",
                      "confidence": 0.95,
                      "policyNumber": "MSG-2026-K-770001",
                      "claimNumber": null,
                      "totalAmountTry": 22000,
                      "summary": {{summaryJson}}
                    }
                    """));
            }

            var match = ChunkIndexRegex.Match(combined);
            var chunkIndex = match.Success ? int.Parse(match.Groups[1].Value) : 1;

            var active = Interlocked.Increment(ref _activeAuditCalls);
            UpdateMax(ref _maxObservedAuditConcurrency, active);
            try
            {
                await Task.Delay(delayByChunkIndex(chunkIndex), cancellationToken);
                if (failChunkIndex == chunkIndex)
                {
                    throw new HttpRequestException($"Simulated chunk {chunkIndex} failure");
                }

                Interlocked.Increment(ref _auditCallsCompleted);
                onChunkCompleted?.Invoke(chunkIndex);

                return new ChatResponse(new ChatMessage(ChatRole.Assistant, $$"""
                    {
                      "complianceStatus": "NeedsReview",
                      "riskLevel": "Medium",
                      "findings": ["Chunk-{{chunkIndex}}-Finding"],
                      "requiresFrontierEscalation": false,
                      "auditSummary": "Audit summary for chunk {{chunkIndex}}."
                    }
                    """));
            }
            finally
            {
                Interlocked.Decrement(ref _activeAuditCalls);
            }
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var r = await GetResponseAsync(messages, options, cancellationToken);
            yield return new ChatResponseUpdate(ChatRole.Assistant, r.Text);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class DelayedScenarioExtractionClient(
        Func<string, int> delayByFileName,
        Action<string>? onCompleted = null) : IChatClient
    {
        private static readonly Regex FileNameRegex = new(@"^File:\s*(.+)$", RegexOptions.Multiline | RegexOptions.Compiled);
        private int _activeCalls;
        private int _maxObservedConcurrency;
        private int _callsCompleted;

        public int MaxObservedConcurrency => Volatile.Read(ref _maxObservedConcurrency);
        public int CallsCompleted => Volatile.Read(ref _callsCompleted);

        public async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var combined = string.Join("\n", messages.Select(m => m.Text));
            var match = FileNameRegex.Match(combined);
            var fileName = match.Success ? match.Groups[1].Value.Trim() : "unknown.pdf";

            var active = Interlocked.Increment(ref _activeCalls);
            UpdateMax(ref _maxObservedConcurrency, active);
            try
            {
                await Task.Delay(delayByFileName(fileName), cancellationToken);
                Interlocked.Increment(ref _callsCompleted);
                onCompleted?.Invoke(fileName);

                var reply = fileName switch
                {
                    "s3_dispatch.pdf" => """
                        { "rows": [{ "rowIndex": 1, "fields": [
                          { "key": "shipment_no", "rawValue": "SHP-2026-0100", "pageNumber": 1 },
                          { "key": "item_code", "rawValue": "SKU-550", "pageNumber": 1 },
                          { "key": "expected_quantity", "rawValue": "100", "pageNumber": 1 },
                          { "key": "unit", "rawValue": "adet", "pageNumber": 1 }
                        ]}]}
                        """,
                    "s3_receipt_1.pdf" => ReceiptJson("TSL-001", "25"),
                    "s3_receipt_2.pdf" => ReceiptJson("TSL-002", "25"),
                    "s3_receipt_3.pdf" => ReceiptJson("TSL-003", "25"),
                    "s3_receipt_4.pdf" => ReceiptJson("TSL-004", "25"),
                    _ => "{}"
                };

                return new ChatResponse(new ChatMessage(ChatRole.Assistant, reply));
            }
            finally
            {
                Interlocked.Decrement(ref _activeCalls);
            }
        }

        private static string ReceiptJson(string receiptNo, string qty) => $$"""
            { "rows": [{ "rowIndex": 1, "fields": [
              { "key": "shipment_no", "rawValue": "SHP-2026-0100", "pageNumber": 1 },
              { "key": "receipt_no", "rawValue": "{{receiptNo}}", "pageNumber": 1 },
              { "key": "item_code", "rawValue": "SKU-550", "pageNumber": 1 },
              { "key": "delivered_quantity", "rawValue": "{{qty}}", "pageNumber": 1 },
              { "key": "unit", "rawValue": "adet", "pageNumber": 1 }
            ]}]}
            """;

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var r = await GetResponseAsync(messages, options, cancellationToken);
            yield return new ChatResponseUpdate(ChatRole.Assistant, r.Text);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class DictionaryConfiguration(Dictionary<string, string?> values, string prefix = "") : IConfigurationSection
    {
        public string? this[string key]
        {
            get => values.TryGetValue(Combine(key), out var v) ? v : null;
            set => values[Combine(key)] = value;
        }

        public string Key => prefix.Contains(':') ? prefix[(prefix.LastIndexOf(':') + 1)..] : prefix;
        public string Path => prefix;
        public string? Value
        {
            get => values.TryGetValue(prefix, out var v) ? v : null;
            set => values[prefix] = value;
        }

        public IEnumerable<IConfigurationSection> GetChildren() => [];
        public Microsoft.Extensions.Primitives.IChangeToken GetReloadToken() =>
            throw new NotSupportedException();
        public IConfigurationSection GetSection(string key) => new DictionaryConfiguration(values, Combine(key));

        private string Combine(string key) => string.IsNullOrEmpty(prefix) ? key : $"{prefix}:{key}";
    }

    private static void UpdateMax(ref int target, int candidate)
    {
        while (true)
        {
            var current = Volatile.Read(ref target);
            if (candidate <= current)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref target, candidate, current) == current)
            {
                return;
            }
        }
    }
}
