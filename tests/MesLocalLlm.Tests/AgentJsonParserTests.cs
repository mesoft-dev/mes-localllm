using MesLocalLlm.Agents.Models;

namespace MesLocalLlm.Tests;

public sealed class AgentJsonParserTests
{
    [Fact]
    public void TryParse_ExtractsJsonFromMarkdownCodeFence()
    {
        const string raw = """
            Here is the classification result:
            ```json
            {
              "category": "DamageAssessment",
              "confidence": 0.95,
              "policyNumber": "MSG-2026-K-884120",
              "claimNumber": "HSR-2026-004912",
              "totalAmountTry": 1620000,
              "summary": "Repair cost exceeds policy limit."
            }
            ```
            """;

        var parsed = AgentJsonParser.TryParse<ClassificationAgentOutput>(raw);

        Assert.NotNull(parsed);
        Assert.Equal("DamageAssessment", parsed!.Category);
        Assert.Equal("MSG-2026-K-884120", parsed.PolicyNumber);
        Assert.Equal(1620000m, parsed.TotalAmountTry);
    }
}
