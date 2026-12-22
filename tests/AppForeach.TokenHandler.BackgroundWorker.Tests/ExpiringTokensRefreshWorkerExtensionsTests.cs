using AppForeach.TokenHandler.Configuration.Options;
using AppForeach.TokenHandler.BackgroundWorker.Options;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Medallion.Threading;

namespace AppForeach.TokenHandler.BackgroundWorker.Tests;

public class ExpiringTokensRefreshWorkerExtensionsTests
{
    [Fact]
    public void AddExpiringTokensRefreshWorker_ConfiguresOidcAndInfrastructureOptions()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Keycloak:Authority"] = "https://idp.example/realms/test",
                ["Keycloak:ClientId"] = "refresh-worker",
                ["Keycloak:ClientSecret"] = "test-secret",
                ["Redis:ConnectionString"] = "redis.example:6379",
                ["ExpiringTokensRefreshWorker:Enabled"] = "true",
                ["ExpiringTokensRefreshWorker:PollingIntervalInMinutes"] = "00:00:30",
                ["ExpiringTokensRefreshWorker:RefreshBeforeExpirationInMinutes"] = "00:08:00",
                ["ExpiringTokensRefreshWorker:AbsoluteExpirationInMinutes"] = "08:00:00"
            })
            .Build();
        var services = new ServiceCollection();

        services.AddExpiringTokensRefreshWorker(configuration);

        using var provider = services.BuildServiceProvider();
        var oidcOptions = provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("oidc");
        Assert.Equal("https://idp.example/realms/test", oidcOptions.Authority);
        Assert.Equal("refresh-worker", oidcOptions.ClientId);
        Assert.Equal("test-secret", oidcOptions.ClientSecret);

        var infrastructureOptions = provider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value;
        Assert.Equal("redis.example:6379", infrastructureOptions.CacheOptions.RedisConnectionString);
        Assert.Equal(TimeSpan.FromMinutes(8), infrastructureOptions.AccessTokenOptions.RefreshBeforeExpirationInMinutes);
        Assert.Equal(TimeSpan.FromHours(8), infrastructureOptions.RefreshTokenOptions.AbsoluteExpirationInMinutes);

        var workerOptions = provider.GetRequiredService<IOptions<ExpiringTokensRefreshWorkerOptions>>().Value;
        Assert.True(workerOptions.Enabled);
        Assert.Equal(TimeSpan.FromSeconds(30), workerOptions.PollingIntervalInMinutes);
        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(IHostedService) && descriptor.ImplementationType == typeof(ExpiringTokensRefreshWorker));
        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(IDistributedLockProvider));
        Assert.Null(provider.GetService<IAuthenticationSchemeProvider>());
    }

    [Fact]
    public void AddExpiringTokensRefreshWorker_RequiresOidcConfiguration()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Redis:ConnectionString"] = "redis.example:6379",
                ["ExpiringTokensRefreshWorker:Enabled"] = "true"
            })
            .Build();
        var services = new ServiceCollection();

        services.AddExpiringTokensRefreshWorker(configuration);
        using var serviceProvider = services.BuildServiceProvider();

        var exception = Assert.Throws<OptionsValidationException>(
            () => serviceProvider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value);

        Assert.Contains("ConfigureOidcOptions.Authority", exception.Message);
        Assert.Contains("ConfigureOidcOptions.ClientId", exception.Message);
        Assert.Contains("ConfigureOidcOptions.ClientSecret", exception.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public void AddExpiringTokensRefreshWorker_DisabledRegistersNothing(string? enabled)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ExpiringTokensRefreshWorker:Enabled"] = enabled
            })
            .Build();
        var services = new ServiceCollection();

        services.AddExpiringTokensRefreshWorker(configuration);

        Assert.Empty(services);
    }

    [Fact]
    public void AddExpiringTokensRefreshWorker_EnabledUsesTimingDefaults()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ExpiringTokensRefreshWorker:Enabled"] = "true",
                ["Redis:ConnectionString"] = "redis.example:6379",
                ["Keycloak:Authority"] = "https://idp.example/realms/test",
                ["Keycloak:ClientId"] = "worker",
                ["Keycloak:ClientSecret"] = "test-secret"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddExpiringTokensRefreshWorker(configuration);
        using var provider = services.BuildServiceProvider();

        Assert.Equal(TimeSpan.FromMinutes(1), provider.GetRequiredService<IOptions<ExpiringTokensRefreshWorkerOptions>>().Value.PollingIntervalInMinutes);
        Assert.Equal(TimeSpan.FromMinutes(5), provider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value.AccessTokenOptions.RefreshBeforeExpirationInMinutes);
    }
}
