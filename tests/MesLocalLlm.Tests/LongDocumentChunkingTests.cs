using System.Text;
using System.Text.Json;
using MesLocalLlm.Agents.Clients;
using MesLocalLlm.Agents.Workflows;
using MesLocalLlm.Core;
using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Infrastructure.Services;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace MesLocalLlm.Tests;

/// <summary>
/// T2 acceptance tests: documents longer than 8,000 characters are audited in page groups
/// so a limit amendment on the final page is never missed, findings cite their source page range,
/// and unread pages preserve the manual-review flag.
/// </summary>
public sealed class LongDocumentChunkingTests
{
    [Fact]
    public async Task LongDocument_WithLimitChangeOnlyOnFinalPage_IsAuditedAndMergedWithSourcePages()
    {
        var sb = new StringBuilder();
        sb.AppendLine("MESGUARD SIGORTA A.S. - GENISLETILMIS KASKO POLICESI");
        sb.AppendLine("Police No: MSG-2026-K-770001");
        sb.AppendLine("Teminat Limiti: 1.000.000 TL | Prim Tutari: 22.000 TL");

        // Pad pages 2..9 to exceed 8,000 characters comfortably.
        for (var page = 2; page <= 9; page++)
        {
            sb.AppendLine($"\n--- Page {page} ---");
            sb.AppendLine($"Genel Sartlar Sayfa {page}: " + new string('A', 1100));
        }

        // Critical limit reduction appears ONLY on page 10 (beyond 8,000 chars!).
        sb.AppendLine("\n--- Page 10 ---");
        sb.AppendLine("ZEYILNAME / EK MADDE: Teminat Limiti 250.000 TL olarak dusurulmustur ve imza eksiktir.");

        var fullText = sb.ToString();
        Assert.True(fullText.Length > DocumentChecks.MaxModelCharacters);

        var chunks = DocumentChunker.SplitByPages(fullText, DocumentChecks.MaxModelCharacters);
        Assert.True(chunks.Count >= 2);
        Assert.Equal(10, chunks[^1].EndPage);
        Assert.Contains("250.000 TL", chunks[^1].Text);

        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();

        var doc = new InsuranceDocument
        {
            FileName = "long_policy_10p.pdf",
            Sha256Hash = "t2-long-hash",
            ExtractedText = fullText,
            PageCount = 10,
            UnreadPages = 0,
            Status = ProcessingStatus.Queued
        };
        db.Documents.Add(doc);
        await db.SaveChangesAsync();

        // Scripted client:
        // Call 1 (Classifier) -> valid Policy
        // Audit calls: if prompt mentions "250.000 TL" (final page chunk!), flag NonCompliant / High!
        // Earlier chunks return Compliant / Low.
        var smartClient = new ChunkAwareFakeClient();
        var settings = new SystemSettings
        {
            Id = 1,
            LocalLlmEndpoint = "http://localhost:11434/v1",
            LocalLlmModel = "mesguard-insurance-lora",
            DefaultEgressPolicy = DataEgressPolicy.LocalOnly
        };

        var workflow = new InsuranceDocumentWorkflow(
            db,
            new FixedSettings(settings),
            new TurkishPiiRedactor(),
            new FakeFactory(smartClient),
            NullLogger<InsuranceDocumentWorkflow>.Instance);

        var processed = await workflow.ProcessDocumentAsync(doc, requestFrontierEscalation: false, overridePolicy: DataEgressPolicy.LocalOnly);

        Assert.Equal(ProcessingStatus.Completed, processed.Status);
        Assert.Equal(ComplianceStatus.NonCompliant, processed.ComplianceStatus);
        Assert.Equal(RiskLevel.High, processed.RiskLevel);

        var findings = JsonSerializer.Deserialize<List<string>>(processed.FindingsJson) ?? [];
        Assert.Contains(findings, f => f.Contains("Page", StringComparison.OrdinalIgnoreCase) && f.Contains("limit amendment", StringComparison.OrdinalIgnoreCase));
        Assert.True(smartClient.AuditChunksInspected >= 2);
    }

    [Fact]
    public async Task LongDocument_WithUnreadPages_PreservesManualReviewFlagEvenWhenReadableChunksPass()
    {
        using var fixture = new TestDatabase();
        await using var db = fixture.CreateContext();

        var doc = new InsuranceDocument
        {
            FileName = "partial_scan.pdf",
            Sha256Hash = "t2-unread-hash",
            ExtractedText = "MESGUARD SIGORTA A.S. Police No: MSG-2026-K-991122 Teminat Limiti: 500.000 TL",
            PageCount = 3,
            UnreadPages = 1,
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
            new FixedSettings(settings),
            new TurkishPiiRedactor(),
            new FakeFactory(new ChunkAwareFakeClient()),
            NullLogger<InsuranceDocumentWorkflow>.Instance);

        var processed = await workflow.ProcessDocumentAsync(doc, requestFrontierEscalation: false, overridePolicy: DataEgressPolicy.LocalOnly);

        Assert.Equal(ComplianceStatus.NeedsReview, processed.ComplianceStatus);
        Assert.True(processed.RiskLevel >= RiskLevel.Medium);
        Assert.Contains("no text that could be read", processed.FindingsJson);
    }

    private sealed class FixedSettings(SystemSettings s) : ISettingsService
    {
        public Task<SystemSettings> GetSettingsAsync(CancellationToken ct = default) => Task.FromResult(s);
        public Task<SystemSettings> UpdateSettingsAsync(SystemSettings u, CancellationToken ct = default) => Task.FromResult(u);
    }

    private sealed class FakeFactory(IChatClient local) : ILlmChatClientFactory
    {
        public IChatClient CreateLocalClient(SystemSettings settings) => local;
        public IChatClient CreateFrontierClient(SystemSettings settings) => throw new InvalidOperationException();
    }

    private sealed class ChunkAwareFakeClient : IChatClient
    {
        private int _calls;
        public int AuditChunksInspected { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default)
        {
            _calls++;
            var combined = string.Join("\n", messages.Select(m => m.Text));
            if (_calls == 1)
            {
                return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, """
                    { "category": "Policy", "confidence": 0.94, "policyNumber": "MSG-2026-K-770001", "claimNumber": null, "totalAmountTry": 22000, "summary": "Long motor policy." }
                    """)));
            }

            AuditChunksInspected++;
            if (combined.Contains("250.000 TL", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, """
                    { "complianceStatus": "NonCompliant", "riskLevel": "High", "findings": ["Final-page limit amendment drops coverage to 250,000 TL without signature"], "requiresFrontierEscalation": true, "auditSummary": "Critical addendum on final page." }
                    """)));
            }

            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, """
                { "complianceStatus": "Compliant", "riskLevel": "Low", "findings": ["Standard clauses look valid"], "requiresFrontierEscalation": false, "auditSummary": "Section compliant." }
                """)));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            var r = await GetResponseAsync(m, o, ct);
            yield return new ChatResponseUpdate(ChatRole.Assistant, r.Text);
        }

        public object? GetService(Type t, object? k = null) => null;
        public void Dispose() { }
    }
}
