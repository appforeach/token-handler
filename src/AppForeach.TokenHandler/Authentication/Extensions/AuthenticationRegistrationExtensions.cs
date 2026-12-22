using AppForeach.TokenHandler.Configuration;
using AppForeach.TokenHandler.Sessions;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.StackExchangeRedis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using StackExchange.Redis;

namespace AppForeach.TokenHandler.Authentication.Extensions;

internal static class AuthenticationRegistrationExtensions
{
    internal static IServiceCollection AddTokenHandlerAuthentication(this IServiceCollection services, TokenHandlerOptions tokenHandlerOptions)
    {
        services.AddHttpContextAccessor();
        services.AddDataProtection().SetApplicationName("AppForeach.TokenHandler");
        services.AddOptions<KeyManagementOptions>()
            .Configure<IOptions<TokenHandlerOptions>, IConnectionMultiplexer>((keyOptions, tokenHandlerOptions, redis) =>
            {
                keyOptions.XmlRepository = new RedisXmlRepository(() => redis.GetDatabase(), tokenHandlerOptions.Value.CacheOptions.DataProtectionKeysRedisKey);
            });

        services.AddAuthentication(options =>
        {
            options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = TokenHandlerDefaults.OidcScheme;
            options.DefaultSignOutScheme = TokenHandlerDefaults.OidcScheme;
        })
        .AddCookie(options =>
        {
            options.Cookie.Name = tokenHandlerOptions.CookieOptions.Name;
            options.SlidingExpiration = tokenHandlerOptions.CookieOptions.SlidingExpiration;
            options.Cookie.HttpOnly = tokenHandlerOptions.CookieOptions.Cookie.HttpOnly;
            options.Cookie.SecurePolicy = tokenHandlerOptions.CookieOptions.Cookie.SecurePolicy;
            options.Cookie.SameSite = tokenHandlerOptions.CookieOptions.Cookie.SameSite;
            options.Cookie.MaxAge = tokenHandlerOptions.CookieOptions.Cookie.MaxAge ?? tokenHandlerOptions.CookieOptions.ExpireTimeSpan;
            options.ExpireTimeSpan = tokenHandlerOptions.CookieOptions.ExpireTimeSpan;
        })
        .AddOpenIdConnect(TokenHandlerDefaults.OidcScheme, options =>
        {
            options.ResponseType = OpenIdConnectResponseType.Code;

            // Tokens remain server-side in token storage.
            options.SaveTokens = false;
            options.GetClaimsFromUserInfoEndpoint = true;

            // Map claims if needed
            if (!options.Scope.Contains("openid"))
            {
                options.Scope.Add("openid");
            }

            if (!options.Scope.Contains("profile"))
            {
                options.Scope.Add("profile");
            }

            options.TokenValidationParameters.NameClaimType = "preferred_username";
            options.TokenValidationParameters.RoleClaimType = "roles";

        });

        services.AddOptions<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme)
            .PostConfigure<SessionStore>((cookieAuthenticationOptions, sessionStore) =>
                cookieAuthenticationOptions.SessionStore = sessionStore);

        services.AddScoped<TokenHandlerOpenIdConnectEvents>();
        services.AddOptions<OpenIdConnectOptions>(TokenHandlerDefaults.OidcScheme)
            .Configure<IOptions<TokenHandlerOptions>>((options, tokenHandlerOptions) =>
            {
                tokenHandlerOptions.Value.ConfigureOidcOptions?.Invoke(options);
                options.EventsType = typeof(TokenHandlerOpenIdConnectEvents);
            });

        services.AddAuthorization();

        return services;
    }
}
