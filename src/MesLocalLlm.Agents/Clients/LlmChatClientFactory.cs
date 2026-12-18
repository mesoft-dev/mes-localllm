using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Net.Sockets;
using MesLocalLlm.Core;
using MesLocalLlm.Core.Entities;
using Microsoft.Extensions.AI;
using OpenAI;

namespace MesLocalLlm.Agents.Clients;

public interface ILlmChatClientFactory
{
    IChatClient CreateLocalClient(SystemSettings settings);
    IChatClient CreateFrontierClient(SystemSettings settings);
}

public sealed class LlmChatClientFactory : ILlmChatClientFactory, IDisposable
{
    private readonly IReadOnlyList<string> _allowedFrontierHosts;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _dnsResolver;
    private readonly HttpClient _localHttpClient;
    private readonly HttpClient _frontierHttpClient;
    private readonly HttpClientPipelineTransport _localTransport;
    private readonly HttpClientPipelineTransport _frontierTransport;

    public LlmChatClientFactory()
        : this(allowedFrontierHosts: null, dnsResolver: null)
    {
    }

    public LlmChatClientFactory(IReadOnlyCollection<string>? allowedFrontierHosts)
        : this(allowedFrontierHosts, dnsResolver: null)
    {
    }

    internal LlmChatClientFactory(
        IReadOnlyCollection<string>? allowedFrontierHosts,
        Func<string, CancellationToken, Task<IPAddress[]>>? dnsResolver)
    {
        _allowedFrontierHosts = allowedFrontierHosts?
            .Where(h => !string.IsNullOrWhiteSpace(h))
            .Select(h => h.Trim())
            .ToArray() ?? [];
        _dnsResolver = dnsResolver ?? Dns.GetHostAddressesAsync;

        _localHttpClient = new HttpClient(CreateLocalHandler(), disposeHandler: true);
        _frontierHttpClient = new HttpClient(CreateFrontierHandler(), disposeHandler: true);
        _localTransport = new HttpClientPipelineTransport(_localHttpClient);
        _frontierTransport = new HttpClientPipelineTransport(_frontierHttpClient);
    }

    /// <summary>
    /// Creates an IChatClient targeting the on-premise Local LLM (Ollama / vLLM OpenAI-compatible endpoint).
    /// Zero data leaves the local network.
    /// </summary>
    public IChatClient CreateLocalClient(SystemSettings settings)
    {
        if (!GovernanceRules.IsLocalNetworkUrl(settings.LocalLlmEndpoint))
        {
            throw new InvalidOperationException(
                "Local LLM endpoint must be a valid http(s) address on the local or private network.");
        }

        var options = new OpenAIClientOptions
        {
            Endpoint = new Uri(settings.LocalLlmEndpoint.Trim()),
            Transport = _localTransport
        };

        var openAiClient = new OpenAIClient(new ApiKeyCredential("local-ollama-no-key"), options);
        return openAiClient.GetChatClient(settings.LocalLlmModel).AsIChatClient();
    }

    /// <summary>
    /// Creates an IChatClient targeting an external Frontier LLM using the configured API key.
    /// Callers MUST enforce DataEgressPolicy before invoking this client.
    /// </summary>
    public IChatClient CreateFrontierClient(SystemSettings settings)
    {
        if (!settings.FrontierEnabled || string.IsNullOrWhiteSpace(settings.FrontierApiKey))
        {
            throw new InvalidOperationException(
                "Frontier LLM is not enabled or API key is not configured in System Settings.");
        }

        if (!GovernanceRules.IsAllowedFrontierUrl(settings.FrontierEndpoint, _allowedFrontierHosts))
        {
            throw new InvalidOperationException(
                "Frontier LLM endpoint must be a valid public https:// address.");
        }

        var options = new OpenAIClientOptions
        {
            Endpoint = new Uri(settings.FrontierEndpoint.Trim()),
            Transport = _frontierTransport
        };

        var openAiClient = new OpenAIClient(new ApiKeyCredential(settings.FrontierApiKey), options);
        return openAiClient.GetChatClient(settings.FrontierModel).AsIChatClient();
    }

    internal SocketsHttpHandler CreateLocalHandler() =>
        CreateGuardedHandler(
            isFrontier: false,
            isAddressAllowed: (_, ip) => GovernanceRules.IsAllowedLocalAddress(ip));

    internal SocketsHttpHandler CreateFrontierHandler() =>
        CreateGuardedHandler(
            isFrontier: true,
            isAddressAllowed: (host, ip) =>
            {
                var allowPrivateProxy = _allowedFrontierHosts.Count > 0 &&
                                        GovernanceRules.IsHostInAllowlist(host, _allowedFrontierHosts);
                return GovernanceRules.IsAllowedFrontierAddress(ip, allowPrivateProxy);
            });

    private SocketsHttpHandler CreateGuardedHandler(
        bool isFrontier,
        Func<string, IPAddress, bool> isAddressAllowed)
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = async (context, cancellationToken) =>
            {
                var host = context.DnsEndPoint.Host.Trim().Trim('[', ']').TrimEnd('.');
                if (string.IsNullOrEmpty(host) || GovernanceRules.IsMetadataHostname(host))
                {
                    throw new HttpRequestException(
                        $"Blocked outbound LLM connection to disallowed host '{context.DnsEndPoint.Host}'.");
                }

                if (isFrontier &&
                    _allowedFrontierHosts.Count > 0 &&
                    !GovernanceRules.IsHostInAllowlist(host, _allowedFrontierHosts))
                {
                    throw new HttpRequestException(
                        $"Blocked outbound Frontier LLM connection to host '{context.DnsEndPoint.Host}' not in allowlist.");
                }

                IPAddress[] resolvedAddresses;
                if (IPAddress.TryParse(host, out var literalIp))
                {
                    resolvedAddresses = [literalIp];
                }
                else
                {
                    resolvedAddresses = await _dnsResolver(host, cancellationToken);
                }

                if (resolvedAddresses.Length == 0)
                {
                    throw new HttpRequestException(
                        $"Could not resolve host '{context.DnsEndPoint.Host}' for outbound LLM connection.");
                }

                var allowedAddresses = resolvedAddresses
                    .Where(ip => isAddressAllowed(host, ip))
                    .ToArray();

                if (allowedAddresses.Length == 0)
                {
                    var kind = isFrontier ? "Frontier" : "Local";
                    throw new HttpRequestException(
                        $"Blocked outbound {kind} LLM connection to '{context.DnsEndPoint.Host}': resolved IP address is outside the allowed network range.");
                }

                Exception? lastError = null;
                foreach (var ip in allowedAddresses)
                {
                    var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try
                    {
                        await socket.ConnectAsync(ip, context.DnsEndPoint.Port, cancellationToken);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (Exception ex)
                    {
                        socket.Dispose();
                        if (ex is OperationCanceledException)
                        {
                            throw;
                        }

                        lastError = ex;
                    }
                }

                throw lastError ?? new HttpRequestException(
                    $"Failed to connect to '{context.DnsEndPoint.Host}'.");
            }
        };
    }

    public void Dispose()
    {
        _localHttpClient.Dispose();
        _frontierHttpClient.Dispose();
    }
}
