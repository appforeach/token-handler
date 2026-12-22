using AppForeach.TokenHandler.Configuration.Extensions;
using AppForeach.TokenHandler.Configuration.Options;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection;

namespace AppForeach.TokenHandler.Tests.Common;

internal static class TestTokenHandlerRegistration
{
    internal static IServiceCollection RegisterTokenHandler(
        IServiceCollection services,
        Action<TokenHandlerOptions>? configureOptions = null,
        Action<OpenIdConnectOptions>? configureOidcOptions = null,
        Action<TokenHandlerOptions>? configureCookieOptions = null)
    {
        services.AddSingleton(TestRedisConnection.Create());
        return services.AddTokenHandler(options =>
        {
            options.CacheOptions.RedisConnectionString = "redis.example:6379";
            options.ConfigureOidcOptions = oidcOptions =>
            {
                oidcOptions.Authority = "https://idp.example/realms/test";
                oidcOptions.ClientId = "test-client";
                oidcOptions.ClientSecret = "test-secret";
                configureOidcOptions?.Invoke(oidcOptions);
            };
            configureOptions?.Invoke(options);
            configureCookieOptions?.Invoke(options);
        });
    }
}
