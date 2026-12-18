using MesLocalLlm.Agents.Clients;
using MesLocalLlm.Agents.Models;
using MesLocalLlm.Agents.Workflows;
using MesLocalLlm.Core.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace MesLocalLlm.Agents;

public static class DependencyInjection
{
    public static IServiceCollection AddInsuranceAgents(
        this IServiceCollection services,
        IConfiguration? configuration = null)
    {
        services.AddSingleton<IOptions<LlmConcurrencyOptions>>(sp =>
        {
            var config = configuration ?? sp.GetService<IConfiguration>();
            var configured = config?.GetSection(LlmConcurrencyOptions.SectionName)[nameof(LlmConcurrencyOptions.MaxConcurrentCalls)];
            var maxConcurrentCalls = int.TryParse(configured, out var parsed)
                ? parsed
                : LlmConcurrencyOptions.DefaultMaxConcurrentCalls;

            return Options.Create(new LlmConcurrencyOptions
            {
                MaxConcurrentCalls = maxConcurrentCalls
            });
        });

        services.AddSingleton<ILlmChatClientFactory>(sp =>
        {
            var config = configuration ?? sp.GetService<IConfiguration>();
            var allowedHosts = ReadFrontierAllowedHosts(config);
            return new LlmChatClientFactory(allowedHosts);
        });
        services.AddScoped<IInsuranceAgentWorkflow, InsuranceDocumentWorkflow>();
        services.AddScoped<IDocumentWorkflow, ScenarioCaseWorkflow>();
        return services;
    }

    private static IReadOnlyList<string> ReadFrontierAllowedHosts(IConfiguration? configuration)
    {
        if (configuration is null)
        {
            return [];
        }

        var section = configuration.GetSection("Llm:FrontierAllowedHosts");
        var items = section.GetChildren()
            .Select(c => c.Value?.Trim())
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v!)
            .ToList();

        if (items.Count == 0 && !string.IsNullOrWhiteSpace(section.Value))
        {
            items.AddRange(section.Value
                .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        return items;
    }
}
