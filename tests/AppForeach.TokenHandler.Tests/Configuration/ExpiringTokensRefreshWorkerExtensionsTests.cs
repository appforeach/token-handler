using AppForeach.TokenHandler.Configuration;
using AppForeach.TokenHandler.Tokens.Refresh;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Medallion.Threading;

namespace AppForeach.TokenHandler.Tests.Configuration;

public class ExpiringTokensRefreshWorkerExtensionsTests
{
    [Fact]
    public void AddExpiringTokensRefreshWorker_ConfiguresOidcAndInfrastructureOptions()
    {
        var services = new ServiceCollection();
        services.AddExpiringTokensRefreshWorker(options =>
        {
            ConfigureWorker(options);
            options.BackgroundRefreshOptions.PollingIntervalInMinutes = TimeSpan.FromSeconds(30);
            options.AccessTokenOptions.RefreshBeforeExpirationInMinutes = TimeSpan.FromMinutes(8);
            options.RefreshTokenOptions.AbsoluteExpirationInMinutes = TimeSpan.FromHours(8);
        });
        services.AddExpiringTokensRefreshWorker(ConfigureWorker);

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
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IHostedService) && descriptor.ImplementationType == typeof(BackgroundTokenRefreshHostedService));
        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(IDistributedLockProvider));
        Assert.Null(provider.GetService<IAuthenticationSchemeProvider>());
    }

    [Fact]
    public void AddExpiringTokensRefreshWorker_RequiresOidcConfiguration()
    {
        var services = new ServiceCollection();
        services.AddExpiringTokensRefreshWorker(options =>
        {
            options.CacheOptions.RedisConnectionString = "redis.example:6379";
            options.BackgroundRefreshOptions.Enabled = true;
        });
        using var serviceProvider = services.BuildServiceProvider();

        var exception = Assert.Throws<OptionsValidationException>(
            () => serviceProvider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value);

        Assert.Contains("ConfigureOidcOptions.Authority", exception.Message);
        Assert.Contains("ConfigureOidcOptions.ClientId", exception.Message);
        Assert.Contains("ConfigureOidcOptions.ClientSecret", exception.Message);
    }

    [Fact]
    public void AddExpiringTokensRefreshWorker_DisabledRegistersNothing()
    {
        var services = new ServiceCollection();
        services.AddExpiringTokensRefreshWorker(_ => { });

        Assert.Empty(services);
    }

    [Fact]
    public void AddExpiringTokensRefreshWorker_EnabledUsesTimingDefaults()
    {
        var services = new ServiceCollection();
        services.AddExpiringTokensRefreshWorker(ConfigureWorker);
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value;
        Assert.True(options.BackgroundRefreshOptions.Enabled);
        Assert.Equal(TimeSpan.FromMinutes(1), options.BackgroundRefreshOptions.PollingIntervalInMinutes);
        Assert.Equal(TimeSpan.FromMinutes(5), options.AccessTokenOptions.RefreshBeforeExpirationInMinutes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AddExpiringTokensRefreshWorker_UsesBffInfrastructureInEitherRegistrationOrder(bool registerWorkerFirst)
    {
        var services = new ServiceCollection();
        void ConfigureBffWorker(TokenHandlerOptions options)
        {
            options.BackgroundRefreshOptions.Enabled = true;
            options.CacheOptions.RedisConnectionString = "redis.example:6379";
            options.BackgroundRefreshOptions.PollingIntervalInMinutes = TimeSpan.FromSeconds(30);
            options.AccessTokenOptions.RefreshBeforeExpirationInMinutes = TimeSpan.FromMinutes(2);
            options.RefreshTokenOptions.AbsoluteExpirationInMinutes = TimeSpan.FromHours(4);
            options.ConfigureOidcOptions = oidc =>
            {
                oidc.Authority = "https://idp.example/realms/test";
                oidc.ClientId = "test-client";
                oidc.ClientSecret = "test-secret";
                oidc.BackchannelTimeout = TimeSpan.FromSeconds(17);
            };
        }

        if (registerWorkerFirst)
            services.AddExpiringTokensRefreshWorker(ConfigureBffWorker);

        Common.TestTokenHandlerRegistration.RegisterTokenHandler(services, options =>
        {
            options.AccessTokenOptions.RefreshBeforeExpirationInMinutes = TimeSpan.FromMinutes(2);
            options.RefreshTokenOptions.AbsoluteExpirationInMinutes = TimeSpan.FromHours(4);
        }, oidc => oidc.CallbackPath = "/gateway/signin-oidc");

        if (!registerWorkerFirst)
            services.AddExpiringTokensRefreshWorker(ConfigureBffWorker);

        services.AddExpiringTokensRefreshWorker(ConfigureBffWorker);
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value;
        var oidcOptions = provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("oidc");
        Assert.Equal("https://idp.example/realms/test", oidcOptions.Authority);
        Assert.Equal("test-client", oidcOptions.ClientId);
        Assert.Equal("/gateway/signin-oidc", oidcOptions.CallbackPath.Value);
        Assert.Equal(TimeSpan.FromSeconds(17), oidcOptions.BackchannelTimeout);
        Assert.Equal("redis.example:6379", options.CacheOptions.RedisConnectionString);
        Assert.Equal(TimeSpan.FromMinutes(2), options.AccessTokenOptions.RefreshBeforeExpirationInMinutes);
        Assert.Equal(TimeSpan.FromHours(4), options.RefreshTokenOptions.AbsoluteExpirationInMinutes);
        Assert.True(options.BackgroundRefreshOptions.Enabled);
        Assert.Equal(TimeSpan.FromSeconds(30), options.BackgroundRefreshOptions.PollingIntervalInMinutes);
        Assert.Single(services, descriptor => descriptor.ImplementationType == typeof(BackgroundTokenRefreshHostedService));
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IDistributedCache));
    }

    private static void ConfigureWorker(TokenHandlerOptions options)
    {
        options.BackgroundRefreshOptions.Enabled = true;
        options.CacheOptions.RedisConnectionString = "redis.example:6379";
        options.ConfigureOidcOptions = oidc =>
        {
            oidc.Authority = "https://idp.example/realms/test";
            oidc.ClientId = "refresh-worker";
            oidc.ClientSecret = "test-secret";
        };
    }
}
