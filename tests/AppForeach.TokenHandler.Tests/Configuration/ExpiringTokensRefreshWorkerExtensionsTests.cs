using AppForeach.TokenHandler.Configuration;
using AppForeach.TokenHandler.Tokens.Refresh;
using AppForeach.TokenHandler.Tokens.Refresh.Options;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Medallion.Threading;

namespace AppForeach.TokenHandler.Tests.Configuration;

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
        Assert.True(infrastructureOptions.BackgroundRefreshOptions.Enabled);
        Assert.Equal(TimeSpan.FromSeconds(30), infrastructureOptions.BackgroundRefreshOptions.PollingIntervalInMinutes);

        var workerOptions = provider.GetRequiredService<IOptions<ExpiringTokensRefreshWorkerOptions>>().Value;
        Assert.True(workerOptions.Enabled);
        Assert.Equal(TimeSpan.FromSeconds(30), workerOptions.PollingIntervalInMinutes);
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IHostedService) && descriptor.ImplementationType == typeof(BackgroundTokenRefreshHostedService));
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
        var options = provider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value;
        Assert.True(options.BackgroundRefreshOptions.Enabled);
        Assert.Equal(TimeSpan.FromMinutes(1), options.BackgroundRefreshOptions.PollingIntervalInMinutes);
        Assert.Equal(TimeSpan.FromMinutes(5), options.AccessTokenOptions.RefreshBeforeExpirationInMinutes);
    }

    [Fact]
    public void AddExpiringTokensRefreshWorker_ReusesBffOptionsAndRegistersOneWorker()
    {
        var services = new ServiceCollection();
        Common.TestTokenHandlerRegistration.RegisterTokenHandler(services, options =>
        {
            options.AccessTokenOptions.RefreshBeforeExpirationInMinutes = TimeSpan.FromMinutes(2);
            options.RefreshTokenOptions.AbsoluteExpirationInMinutes = TimeSpan.FromHours(4);
        });
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ExpiringTokensRefreshWorker:Enabled"] = "true",
            ["ExpiringTokensRefreshWorker:PollingIntervalInMinutes"] = "00:00:30",
            ["ExpiringTokensRefreshWorker:RefreshBeforeExpirationInMinutes"] = "00:08:00",
            ["ExpiringTokensRefreshWorker:AbsoluteExpirationInMinutes"] = "08:00:00",
            ["Redis:ConnectionString"] = "other-redis.example:6379",
            ["Keycloak:Authority"] = "https://other.example/realms/test"
        }).Build();

        services.AddExpiringTokensRefreshWorker(configuration);
        services.AddExpiringTokensRefreshWorker(configuration);

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value;
        var oidcOptions = provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("oidc");
        Assert.Equal("https://idp.example/realms/test", oidcOptions.Authority);
        Assert.Equal("test-client", oidcOptions.ClientId);
        Assert.Equal("redis.example:6379", options.CacheOptions.RedisConnectionString);
        Assert.Equal(TimeSpan.FromMinutes(2), options.AccessTokenOptions.RefreshBeforeExpirationInMinutes);
        Assert.Equal(TimeSpan.FromHours(4), options.RefreshTokenOptions.AbsoluteExpirationInMinutes);
        Assert.Equal(TimeSpan.FromSeconds(30), provider.GetRequiredService<IOptions<ExpiringTokensRefreshWorkerOptions>>().Value.PollingIntervalInMinutes);
        Assert.True(options.BackgroundRefreshOptions.Enabled);
        Assert.Equal(TimeSpan.FromSeconds(30), options.BackgroundRefreshOptions.PollingIntervalInMinutes);
        Assert.Single(services, descriptor => descriptor.ImplementationType == typeof(BackgroundTokenRefreshHostedService));
    }

    [Fact]
    public void AddExpiringTokensRefreshWorker_WhenBffHostedServiceIsEnabled_DoesNotRegisterAnotherWorker()
    {
        var services = new ServiceCollection();
        Common.TestTokenHandlerRegistration.RegisterTokenHandler(services, options =>
        {
            options.BackgroundRefreshOptions.Enabled = true;
            options.BackgroundRefreshOptions.PollingIntervalInMinutes = TimeSpan.FromMinutes(2);
        });
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ExpiringTokensRefreshWorker:Enabled"] = "true",
            ["ExpiringTokensRefreshWorker:PollingIntervalInMinutes"] = "00:00:30"
        }).Build();

        services.AddExpiringTokensRefreshWorker(configuration);

        Assert.Single(services, descriptor => descriptor.ImplementationType == typeof(BackgroundTokenRefreshHostedService));
        using var provider = services.BuildServiceProvider();
        Assert.Equal(TimeSpan.FromMinutes(2), provider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value.BackgroundRefreshOptions.PollingIntervalInMinutes);
    }
}
