using System.ClientModel;
using MesLocalLlm.Core.Entities;
using Microsoft.Extensions.AI;
using OpenAI;

namespace MesLocalLlm.Agents.Clients;

public interface ILlmChatClientFactory
{
    IChatClient CreateLocalClient(SystemSettings settings);
    IChatClient CreateFrontierClient(SystemSettings settings);
}

public sealed class LlmChatClientFactory : ILlmChatClientFactory
{
    /// <summary>
    /// Creates an IChatClient targeting the on-premise Local LLM (Ollama / vLLM OpenAI-compatible endpoint).
    /// Zero data leaves the local network.
    /// </summary>
    public IChatClient CreateLocalClient(SystemSettings settings)
    {
        var options = new OpenAIClientOptions
        {
            Endpoint = new Uri(settings.LocalLlmEndpoint)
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

        var options = new OpenAIClientOptions
        {
            Endpoint = new Uri(settings.FrontierEndpoint)
        };

        var openAiClient = new OpenAIClient(new ApiKeyCredential(settings.FrontierApiKey), options);
        return openAiClient.GetChatClient(settings.FrontierModel).AsIChatClient();
    }
}
