using MesLocalLlm.Infrastructure;
using MesLocalLlm.Infrastructure.Data;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MesLocalLlm.Tests;

public sealed class InfrastructureStartupTests
{
    [Fact]
    public void AddInfrastructure_ThrowsWhenConnectionStringIsMissingInProduction()
    {
        var services = new ServiceCollection();
        var emptyConfig = new ConfigurationBuilder().Build();

        var ex = Assert.Throws<InvalidOperationException>(() =>
            services.AddInfrastructure(emptyConfig));

        Assert.Contains("DefaultConnection", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AddInfrastructure_ThrowsWhenConnectionStringIsBlank(string blankValue)
    {
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = blankValue
            })
            .Build();

        Assert.Throws<InvalidOperationException>(() =>
            services.AddInfrastructure(config, isDevelopment: false));
        Assert.Throws<InvalidOperationException>(() =>
            services.AddInfrastructure(config, isDevelopment: true));
    }

    [Theory]
    [InlineData("Host=localhost;Port=5432;Database=mes_localllm;Username=mesoft;Password=mesoft_local_dev_password")]
    [InlineData("Host=localhost;Port=5432;Database=mes_localllm;Username=mesoft;Password=CHANGE_ME_STRONG_PASSWORD")]
    [InlineData("Host=localhost;Port=5432;Database=mes_localllm;Username=mesoft;Password=change_me")]
    [InlineData("Host=localhost;Port=5432;Database=mes_localllm;Username=mesoft;Password=password")]
    [InlineData("Host=localhost;Port=5432;Database=mes_localllm;Username=mesoft")]
    [InlineData("Host=localhost;Port=5432;Database=mes_localllm;Username=mesoft;Password=")]
    public void AddInfrastructure_RejectsMissingOrPlaceholderPasswordsInNonDevelopment(string connectionString)
    {
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = connectionString
            })
            .Build();

        Assert.Throws<InvalidOperationException>(() =>
            services.AddInfrastructure(config, isDevelopment: false));
    }

    [Fact]
    public void AddInfrastructure_AllowsLocalDevPasswordInDevelopment()
    {
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] =
                    "Host=localhost;Port=5432;Database=mes_localllm;Username=mesoft;Password=mesoft_local_dev_password"
            })
            .Build();

        services.AddInfrastructure(config, isDevelopment: true);

        Assert.Contains(services, d => d.ServiceType == typeof(AppDbContext));
    }

    [Fact]
    public void AddInfrastructure_SucceedsInProductionWithExplicitStrongPassword()
    {
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] =
                    "Host=db.internal;Port=5432;Database=mes_localllm;Username=mesoft;Password=Pr0d!StrongRandomPassword_2026"
            })
            .Build();

        services.AddInfrastructure(config, isDevelopment: false);

        Assert.Contains(services, d => d.ServiceType == typeof(AppDbContext));
    }
}
