using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Core.Scenarios;
using MesLocalLlm.Infrastructure.Data;
using MesLocalLlm.Infrastructure.Scenarios;
using MesLocalLlm.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MesLocalLlm.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? "Host=localhost;Port=5432;Database=mes_localllm;Username=mesoft;Password=mesoft_local_dev_password";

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
