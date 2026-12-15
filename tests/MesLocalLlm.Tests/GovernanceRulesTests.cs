using MesLocalLlm.Core;
using MesLocalLlm.Core.Enums;

namespace MesLocalLlm.Tests;

public sealed class GovernanceRulesTests
{
    [Theory]
    [InlineData(DataEgressPolicy.LocalOnly, DataEgressPolicy.AllowFrontier, DataEgressPolicy.LocalOnly)]
    [InlineData(DataEgressPolicy.RedactedFrontier, DataEgressPolicy.AllowFrontier, DataEgressPolicy.RedactedFrontier)]
    [InlineData(DataEgressPolicy.AllowFrontier, DataEgressPolicy.LocalOnly, DataEgressPolicy.LocalOnly)]
    [InlineData(DataEgressPolicy.RedactedFrontier, null, DataEgressPolicy.RedactedFrontier)]
    public void EffectivePolicy_NeverLoosensTheDefault(
        DataEgressPolicy defaultPolicy, DataEgressPolicy? requested, DataEgressPolicy expected)
    {
        Assert.Equal(expected, GovernanceRules.EffectivePolicy(defaultPolicy, requested));
    }

    [Theory]
    [InlineData("http://localhost:11434/v1", true)]
    [InlineData("http://127.0.0.1:11434/v1", true)]
    [InlineData("http://192.168.1.20:8000/v1", true)]
    [InlineData("http://ollama:11434/v1", true)]
    [InlineData("http://gpu-box.local/v1", true)]
    [InlineData("https://api.openai.com/v1", false)]
    [InlineData("http://8.8.8.8/v1", false)]
    [InlineData("not a url", false)]
    [InlineData(null, false)]
    public void IsLocalNetworkUrl_AcceptsOnlyLocalAddresses(string? url, bool expected)
    {
        Assert.Equal(expected, GovernanceRules.IsLocalNetworkUrl(url));
    }

    [Fact]
    public void TruncateFileName_KeepsTheExtension()
    {
        var result = GovernanceRules.TruncateFileName(new string('a', 300) + ".pdf", 260);

        Assert.Equal(260, result.Length);
        Assert.EndsWith(".pdf", result);
    }

    [Fact]
    public void TruncateFileName_HandlesAnExtensionLongerThanTheLimit()
    {
        var result = GovernanceRules.TruncateFileName("a." + new string('b', 300), 260);

        Assert.Equal(260, result.Length);
    }
}
