using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Core.Scenarios;
using MesLocalLlm.Infrastructure.Data;
using MesLocalLlm.Infrastructure.Scenarios;
using MesLocalLlm.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace MesLocalLlm.Infrastructure;

public static class DependencyInjection
{
    private static readonly HashSet<string> DisallowedNonDevelopmentPasswords = new(StringComparer.OrdinalIgnoreCase)
    {
        "mesoft_local_dev_password",
        "CHANGE_ME_STRONG_PASSWORD",
        "change_me",
        "changeme",
        "password",
        "postgres",
        "replace_me",
        "your_password_here"
    };

    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        bool isDevelopment = false)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Database connection string 'ConnectionStrings:DefaultConnection' is required. " +
                "Configure it via the 'ConnectionStrings__DefaultConnection' environment variable or user secrets.");
        }

        NpgsqlConnectionStringBuilder csb;
        try
        {
            csb = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            throw new InvalidOperationException(
                "Database connection string 'ConnectionStrings:DefaultConnection' is invalid.", ex);
        }

        if (!isDevelopment)
        {
            if (string.IsNullOrWhiteSpace(csb.Password))
            {
                throw new InvalidOperationException(
                    "Database connection string 'ConnectionStrings:DefaultConnection' must specify a non-empty Password in non-Development environments.");
            }

            if (DisallowedNonDevelopmentPasswords.Contains(csb.Password.Trim()))
            {
                throw new InvalidOperationException(
                    "Database connection string 'ConnectionStrings:DefaultConnection' cannot use a default or placeholder password in non-Development environments.");
            }
        }

        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(connectionString));

        services.AddSingleton<IPdfTextExtractor, PdfPigTextExtractor>();
        services.AddSingleton<IPiiRedactor, TurkishPiiRedactor>();
        services.AddSingleton<IOcrService, TesseractOcrService>();
        services.AddSingleton<IScenarioRegistry, FileSystemScenarioRegistry>();
        services.AddSingleton<UploadLockPool>();
        services.AddSingleton<IDocumentJobQueueSignal, DocumentJobQueueSignal>();
        services.AddScoped<ISettingsService, SettingsService>();
        services.AddScoped<IDocumentDeletionService, DocumentDeletionService>();
        services.AddScoped<IDocumentUploadRegistrationService, DocumentUploadRegistrationService>();
        services.AddScoped<IRetentionService, RetentionService>();
        services.AddScoped<IDocumentJobQueueService, DocumentJobQueueService>();

        return services;
    }
}
