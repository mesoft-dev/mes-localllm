using System.Net;
using System.Net.Sockets;
using System.Text;
using MesLocalLlm.Agents.Clients;
using MesLocalLlm.Core;
using MesLocalLlm.Core.Entities;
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
    [InlineData("http://[::1]:11434/v1", true)]
    [InlineData("http://192.168.1.20:8000/v1", true)]
    [InlineData("http://10.0.0.5:8000/v1", true)]
    [InlineData("http://172.16.0.10:8000/v1", true)]
    [InlineData("http://[fd00::1]:8000/v1", true)]
    [InlineData("http://ollama:11434/v1", true)]
    [InlineData("http://gpu-box.local/v1", true)]
    [InlineData("http://vllm.corp.internal/v1", true)]
    [InlineData("http://169.254.169.254/v1", false)]
    [InlineData("http://[::ffff:169.254.169.254]/v1", false)]
    [InlineData("http://[fe80::1]/v1", false)]
    [InlineData("http://0.0.0.0:11434/v1", false)]
    [InlineData("http://[::]:11434/v1", false)]
    [InlineData("http://224.0.0.1/v1", false)]
    [InlineData("http://[ff02::1]/v1", false)]
    [InlineData("http://metadata.google.internal/computeMetadata/v1", false)]
    [InlineData("http://metadata.google.internal./computeMetadata/v1", false)]
    [InlineData("http://metadata.goog/computeMetadata/v1", false)]
    [InlineData("http://instance-data.ec2.internal/latest/meta-data", false)]
    [InlineData("http://user:pass@localhost:11434/v1", false)]
    [InlineData("https://api.openai.com/v1", false)]
    [InlineData("http://8.8.8.8/v1", false)]
    [InlineData("not a url", false)]
    [InlineData(null, false)]
    public void IsLocalNetworkUrl_AcceptsOnlyLocalAddresses(string? url, bool expected)
    {
        Assert.Equal(expected, GovernanceRules.IsLocalNetworkUrl(url));
    }

    [Theory]
    [InlineData("https://api.openai.com/v1", true)]
    [InlineData("https://openrouter.ai/api/v1", true)]
    [InlineData("https://8.8.8.8/v1", true)]
    [InlineData("https://[2606:4700:4700::1111]/v1", true)]
    [InlineData("http://api.openai.com/v1", false)]
    [InlineData("https://user:pass@api.openai.com/v1", false)]
    [InlineData("http://127.0.0.1:18080/v1", false)]
    [InlineData("https://127.0.0.1:18080/v1", false)]
    [InlineData("https://[::1]/v1", false)]
    [InlineData("https://[::ffff:127.0.0.1]/v1", false)]
    [InlineData("http://169.254.169.254/latest/meta-data/", false)]
    [InlineData("https://169.254.169.254/v1", false)]
    [InlineData("https://[::ffff:169.254.169.254]/v1", false)]
    [InlineData("https://[fe80::1]/v1", false)]
    [InlineData("https://10.0.0.5/v1", false)]
    [InlineData("https://172.16.0.10/v1", false)]
    [InlineData("https://192.168.1.20/v1", false)]
    [InlineData("https://100.100.100.200/v1", false)]
    [InlineData("https://0.0.0.0/v1", false)]
    [InlineData("https://localhost/v1", false)]
    [InlineData("https://ollama/v1", false)]
    [InlineData("https://gpu-box.local/v1", false)]
    [InlineData("https://vllm.corp.internal/v1", false)]
    [InlineData("https://metadata.google.internal/computeMetadata/v1", false)]
    [InlineData("https://metadata.goog/computeMetadata/v1", false)]
    [InlineData("not a url", false)]
    [InlineData(null, false)]
    public void IsAllowedFrontierUrl_RequiresPublicHttpsEndpoints(string? url, bool expected)
    {
        Assert.Equal(expected, GovernanceRules.IsAllowedFrontierUrl(url));
    }

    [Fact]
    public void IsAllowedFrontierUrl_RespectsOptionalAllowlistForPrivateHttpsProxy()
    {
        string[] allowlist = ["llm-proxy.corp.internal", "10.20.30.40"];

        Assert.True(GovernanceRules.IsAllowedFrontierUrl("https://llm-proxy.corp.internal/v1", allowlist));
        Assert.True(GovernanceRules.IsAllowedFrontierUrl("https://10.20.30.40/v1", allowlist));
        Assert.False(GovernanceRules.IsAllowedFrontierUrl("http://llm-proxy.corp.internal/v1", allowlist));
        Assert.False(GovernanceRules.IsAllowedFrontierUrl("https://api.openai.com/v1", allowlist));
        Assert.False(GovernanceRules.IsAllowedFrontierUrl("https://metadata.google.internal/v1", ["metadata.google.internal"]));
        Assert.False(GovernanceRules.IsAllowedFrontierUrl("https://169.254.169.254/v1", ["169.254.169.254"]));
        Assert.False(GovernanceRules.IsAllowedFrontierUrl("https://127.0.0.1/v1", ["127.0.0.1"]));
    }

    [Fact]
    public void LlmChatClientFactory_CreateFrontierClient_RefusesLoopbackPlaintextAndMetadata()
    {
        using var factory = new LlmChatClientFactory();

        foreach (var badUrl in new[]
                 {
                     "http://127.0.0.1:18080/v1",
                     "https://127.0.0.1:18080/v1",
                     "http://169.254.169.254/latest/meta-data/",
                     "http://api.openai.com/v1",
                     "https://metadata.google.internal/computeMetadata/v1",
                     "https://10.0.0.5/v1"
                 })
        {
            var settings = new SystemSettings
            {
                FrontierEnabled = true,
                FrontierApiKey = "sk-test-secret",
                FrontierEndpoint = badUrl,
                FrontierModel = "gpt-4o"
            };

            Assert.Throws<InvalidOperationException>(() => factory.CreateFrontierClient(settings));
        }
    }

    [Fact]
    public void LlmChatClientFactory_CreateLocalClient_RefusesLinkLocalMetadataAndPublic()
    {
        using var factory = new LlmChatClientFactory();

        foreach (var badUrl in new[]
                 {
                     "http://169.254.169.254/v1",
                     "http://[fe80::1]/v1",
                     "http://metadata.google.internal/computeMetadata/v1",
                     "https://api.openai.com/v1"
                 })
        {
            var settings = new SystemSettings
            {
                LocalLlmEndpoint = badUrl,
                LocalLlmModel = "local-model"
            };

            Assert.Throws<InvalidOperationException>(() => factory.CreateLocalClient(settings));
        }
    }

    [Fact]
    public async Task LlmChatClientFactory_ConnectCallback_BlocksDnsRebindingToDisallowedIps()
    {
        using var factory = new LlmChatClientFactory(
            allowedFrontierHosts: null,
            dnsResolver: (host, _) => host switch
            {
                "rebind-loopback.example.com" => Task.FromResult(new[] { IPAddress.Loopback }),
                "rebind-metadata.example.com" => Task.FromResult(new[] { IPAddress.Parse("169.254.169.254") }),
                "rebind-public.internal" => Task.FromResult(new[] { IPAddress.Parse("8.8.8.8") }),
                _ => Task.FromResult(Array.Empty<IPAddress>())
            });

        using var frontierHandler = factory.CreateFrontierHandler();
        Assert.False(frontierHandler.AllowAutoRedirect);
        using var frontierHttp = new HttpClient(frontierHandler);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            frontierHttp.GetAsync("https://rebind-loopback.example.com/v1/models"));
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            frontierHttp.GetAsync("https://rebind-metadata.example.com/v1/models"));

        using var localHandler = factory.CreateLocalHandler();
        Assert.False(localHandler.AllowAutoRedirect);
        using var localHttp = new HttpClient(localHandler);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            localHttp.GetAsync("http://rebind-public.internal/v1/models"));
    }

    [Fact]
    public async Task LlmChatClientFactory_LocalHandler_DoesNotFollowRedirects()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            await using var stream = client.GetStream();
            var buffer = new byte[1024];
            _ = await stream.ReadAsync(buffer);
            var response = "HTTP/1.1 302 Found\r\nLocation: http://169.254.169.254/latest/meta-data/\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response));
        });

        try
        {
            using var factory = new LlmChatClientFactory();
            using var handler = factory.CreateLocalHandler();
            using var http = new HttpClient(handler);

            using var response = await http.GetAsync($"http://127.0.0.1:{port}/v1/chat/completions");
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            await serverTask;
        }
        finally
        {
            listener.Stop();
        }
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
