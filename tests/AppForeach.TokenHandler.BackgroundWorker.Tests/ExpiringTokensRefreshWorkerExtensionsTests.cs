using AppForeach.TokenHandler.BackgroundWorker.Options;
using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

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
                ["ExpiringTokensRefreshWorker:PollingIntervalInMinutes"] = "00:00:30",
                ["ExpiringTokensRefreshWorker:RefreshBeforeExpirationInMinutes"] = "00:08:00"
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

        var workerOptions = provider.GetRequiredService<IOptions<ExpiringTokensRefreshWorkerOptions>>().Value;
        Assert.Equal(TimeSpan.FromSeconds(30), workerOptions.PollingIntervalInMinutes);
        Assert.Null(provider.GetService<IAuthenticationSchemeProvider>());
    }

    [Fact]
    public void AddExpiringTokensRefreshWorker_RequiresOidcConfiguration()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Redis:ConnectionString"] = "redis.example:6379"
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
}
