using MesLocalLlm.Agents.Clients;
using MesLocalLlm.Agents.Workflows;
using MesLocalLlm.Core.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace MesLocalLlm.Agents;

public static class DependencyInjection
{
    public static IServiceCollection AddInsuranceAgents(this IServiceCollection services)
    {
        services.AddSingleton<ILlmChatClientFactory, LlmChatClientFactory>();
        services.AddScoped<IInsuranceAgentWorkflow, InsuranceDocumentWorkflow>();
        services.AddScoped<IDocumentWorkflow, ScenarioCaseWorkflow>();
        return services;
    }
}
