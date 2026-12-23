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
        oidcOptions.Authority.ShouldBe("https://idp.example/realms/test");
        oidcOptions.ClientId.ShouldBe("refresh-worker");
        oidcOptions.ClientSecret.ShouldBe("test-secret");

        var infrastructureOptions = provider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value;
        infrastructureOptions.CacheOptions.RedisConnectionString.ShouldBe("redis.example:6379");
        infrastructureOptions.AccessTokenOptions.RefreshBeforeExpirationInMinutes.ShouldBe(TimeSpan.FromMinutes(8));
        infrastructureOptions.RefreshTokenOptions.AbsoluteExpirationInMinutes.ShouldBe(TimeSpan.FromHours(8));
        infrastructureOptions.BackgroundRefreshOptions.Enabled.ShouldBeTrue();
        infrastructureOptions.BackgroundRefreshOptions.PollingIntervalInMinutes.ShouldBe(TimeSpan.FromSeconds(30));
        services.Where(descriptor => descriptor.ServiceType == typeof(IHostedService) && descriptor.ImplementationType == typeof(BackgroundTokenRefreshHostedService)).ShouldHaveSingleItem();
        services.ShouldContain(descriptor => descriptor.ServiceType == typeof(IDistributedLockProvider));
        provider.GetService<IAuthenticationSchemeProvider>().ShouldBeNull();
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

        var exception = Should.Throw<OptionsValidationException>(
            () => serviceProvider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value).ShouldBeOfType<OptionsValidationException>();

        exception.Message.ShouldContain("ConfigureOidcOptions.Authority", Case.Sensitive);
        exception.Message.ShouldContain("ConfigureOidcOptions.ClientId", Case.Sensitive);
        exception.Message.ShouldContain("ConfigureOidcOptions.ClientSecret", Case.Sensitive);
    }

    [Fact]
    public void AddExpiringTokensRefreshWorker_DisabledRegistersNothing()
    {
        var services = new ServiceCollection();
        services.AddExpiringTokensRefreshWorker(_ => { });

        services.ShouldBeEmpty();
    }

    [Fact]
    public void AddExpiringTokensRefreshWorker_EnabledUsesTimingDefaults()
    {
        var services = new ServiceCollection();
        services.AddExpiringTokensRefreshWorker(ConfigureWorker);
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value;
        options.BackgroundRefreshOptions.Enabled.ShouldBeTrue();
        options.BackgroundRefreshOptions.PollingIntervalInMinutes.ShouldBe(TimeSpan.FromMinutes(1));
        options.AccessTokenOptions.RefreshBeforeExpirationInMinutes.ShouldBe(TimeSpan.FromMinutes(5));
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
        oidcOptions.Authority.ShouldBe("https://idp.example/realms/test");
        oidcOptions.ClientId.ShouldBe("test-client");
        oidcOptions.CallbackPath.Value.ShouldBe("/gateway/signin-oidc");
        oidcOptions.BackchannelTimeout.ShouldBe(TimeSpan.FromSeconds(17));
        options.CacheOptions.RedisConnectionString.ShouldBe("redis.example:6379");
        options.AccessTokenOptions.RefreshBeforeExpirationInMinutes.ShouldBe(TimeSpan.FromMinutes(2));
        options.RefreshTokenOptions.AbsoluteExpirationInMinutes.ShouldBe(TimeSpan.FromHours(4));
        options.BackgroundRefreshOptions.Enabled.ShouldBeTrue();
        options.BackgroundRefreshOptions.PollingIntervalInMinutes.ShouldBe(TimeSpan.FromSeconds(30));
        services.Where(descriptor => descriptor.ImplementationType == typeof(BackgroundTokenRefreshHostedService)).ShouldHaveSingleItem();
        services.Where(descriptor => descriptor.ServiceType == typeof(IDistributedCache)).ShouldHaveSingleItem();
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
