using MesLocalLlm.Core.Entities;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace MesLocalLlm.Infrastructure.Services;

public sealed class SettingsService(AppDbContext dbContext, IConfiguration configuration) : ISettingsService
{
    public async Task<SystemSettings> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        var existing = await dbContext.Settings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, cancellationToken);
        if (existing is not null)
        {
            return existing;
        }

        var defaults = CreateDefaultsFromConfig();
        dbContext.Settings.Add(defaults);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return defaults;
        }
        catch (DbUpdateException)
        {
            // Another request inserted the row first; use that one.
            dbContext.Entry(defaults).State = EntityState.Detached;
            var winner = await dbContext.Settings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, cancellationToken);
            if (winner is null)
            {
                throw;
            }

            return winner;
        }
    }

    public async Task<SystemSettings> UpdateSettingsAsync(SystemSettings updated, CancellationToken cancellationToken = default)
    {
        var existing = await dbContext.Settings.FirstOrDefaultAsync(x => x.Id == 1, cancellationToken);
        if (existing is null)
        {
            updated.Id = 1;
            updated.UpdatedAtUtc = DateTimeOffset.UtcNow;
            dbContext.Settings.Add(updated);
        }
        else
        {
            // A saved key must not follow the endpoint to a new address.
            if (!string.Equals(existing.FrontierEndpoint.TrimEnd('/'), updated.FrontierEndpoint.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            {
                existing.FrontierApiKey = null;
            }

            existing.LocalLlmEndpoint = updated.LocalLlmEndpoint.Trim();
            existing.LocalLlmModel = updated.LocalLlmModel.Trim();
            existing.FrontierEnabled = updated.FrontierEnabled;
            existing.FrontierEndpoint = updated.FrontierEndpoint.Trim();
            existing.FrontierModel = updated.FrontierModel.Trim();
            if (!string.IsNullOrWhiteSpace(updated.FrontierApiKey))
            {
                existing.FrontierApiKey = updated.FrontierApiKey.Trim();
            }
            existing.DefaultEgressPolicy = updated.DefaultEgressPolicy;
            existing.UpdatedAtUtc = DateTimeOffset.UtcNow;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return existing ?? updated;
    }

    private SystemSettings CreateDefaultsFromConfig()
    {
        var policyRaw = configuration["Llm:DefaultDataEgressPolicy"] ?? "LocalOnly";
        var parsedPolicy = Enum.TryParse<DataEgressPolicy>(policyRaw, ignoreCase: true, out var policy)
            ? policy
            : DataEgressPolicy.LocalOnly;

        return new SystemSettings
        {
            Id = 1,
            LocalLlmEndpoint = configuration["Llm:LocalEndpoint"] ?? "http://localhost:11434/v1",
            LocalLlmModel = configuration["Llm:LocalModel"] ?? "mesguard-insurance-lora",
            FrontierEnabled = bool.TryParse(configuration["Llm:FrontierEnabled"], out var fe) && fe,
            FrontierEndpoint = configuration["Llm:FrontierEndpoint"] ?? "https://api.openai.com/v1",
            FrontierModel = configuration["Llm:FrontierModel"] ?? "gpt-4o",
            FrontierApiKey = configuration["Llm:FrontierApiKey"],
            DefaultEgressPolicy = parsedPolicy,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
    }
}
