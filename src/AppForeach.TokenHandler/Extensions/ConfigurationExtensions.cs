using AppForeach.TokenHandler.Middleware;
using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Services;
using AppForeach.TokenHandler.Services.Date_Time_Provider;
using AppForeach.TokenHandler.Services.Expiring_Sessions_Refresh;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using System.Diagnostics;

namespace AppForeach.TokenHandler.Extensions;

public static class ConfigurationExtensions
{
    /// <summary>
    /// Name of the <see cref="HttpClient"/> the token handler uses to call the token endpoint (refresh).
    /// </summary>
    public const string TokenHandlerHttpClientName = "TokenHandler";

    public static IServiceCollection AddExpiringTokensRefreshInfrastructure(this IServiceCollection services, Action<TokenHandlerOptions> configureOptions)
    {
        ArgumentNullException.ThrowIfNull(configureOptions);
        services.Configure<TokenHandlerOptions>(options =>
        {
            configureOptions(options);
            options.ValidateRequiredOptions();
        });
        services.AddMemoryCache();

        //services.AddDistributedMemoryCache(); // For development/testing, replace with Redis in production

        // Configure Redis as distributed cache. The connection is resolved from the shared options object.
        services.AddStackExchangeRedisCache(options => options.InstanceName = "TokenHandler_");
        services.AddOptions<RedisCacheOptions>()
            .Configure<IOptions<TokenHandlerOptions>>((redisOptions, tokenHandlerOptions) =>
                redisOptions.Configuration = tokenHandlerOptions.Value.CacheOptions.RedisConnectionString);

        services.AddHybridCache();
        services.AddHttpClient(TokenHandlerHttpClientName);
        services.TryAddSingleton<ITokenStorageService, TokenStorageService>();
        services.TryAddSingleton<IDateTimeProvider, DateTimeProvider>();
        services.TryAddSingleton<ITokenService, TokenService>();
        services.TryAddSingleton<ITokenRefreshService, TokenRefreshService>();
        services.TryAddSingleton<IExpiringTokensRefreshService, ExpiringTokensRefreshService>();
        return services;
    }

    public static IServiceCollection AddTokenHandler(this IServiceCollection services, Action<TokenHandlerOptions> configureOptions)
    {
        ArgumentNullException.ThrowIfNull(configureOptions);
        services.AddExpiringTokensRefreshInfrastructure(configureOptions);

        services.AddHttpContextAccessor();

        services.AddAuthentication(options =>
        {
            options.DefaultScheme = "Cookies";
            options.DefaultChallengeScheme = "oidc";
        })
        .AddCookie(options =>
        {
            options.LoginPath = "/Account/Login/";
        })
       .AddOpenIdConnect("oidc", options =>
       {
           options.ResponseType = OpenIdConnectResponseType.Code;

           options.SaveTokens = true;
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

           options.TokenValidationParameters ??= new TokenValidationParameters();
           options.TokenValidationParameters.NameClaimType = "preferred_username";
           options.TokenValidationParameters.RoleClaimType = "roles";

       })
       .AddScheme<AuthenticationSchemeOptions, TokenHandlerSessionAuthenticationHandler>(
           TokenHandlerSessionDefaults.AuthenticationScheme, configureOptions: null);

        services.AddOptions<OpenIdConnectOptions>("oidc")
            .Configure<IOptions<TokenHandlerOptions>>((options, tokenHandlerOptions) =>
            {
                tokenHandlerOptions.Value.ConfigureOidcOptions?.Invoke(options);
                ConfigureTokenHandlerEvents(options);
            });
        
        services.AddAuthorization();

        return services;
    }

    private static void ConfigureTokenHandlerEvents(OpenIdConnectOptions options)
    {
        var configuredEvents = options.Events ?? new OpenIdConnectEvents();
        var configuredOnAuthorizationCodeReceived = configuredEvents.OnAuthorizationCodeReceived;
        var configuredOnTokenValidated = configuredEvents.OnTokenValidated;
        var configuredOnAuthenticationFailed = configuredEvents.OnAuthenticationFailed;
        options.Events = configuredEvents;
        options.Events.OnAuthorizationCodeReceived = async context =>
        {
            Debug.WriteLine($"Received auth code: {context.ProtocolMessage.Code}");
            if (configuredOnAuthorizationCodeReceived is not null)
            {
                await configuredOnAuthorizationCodeReceived(context);
            }
        };
        options.Events.OnTokenValidated = async context =>
        {
            Debug.WriteLine($"Authenticated user: {context.Principal?.Identity?.Name}");

            if (context.TokenEndpointResponse is not null)
            {
                var tokenService = context.HttpContext.RequestServices.GetRequiredService<ITokenService>();
                var sessionId = await tokenService.CreateSession(context.TokenEndpointResponse);
                context.SetCookie(sessionId);
            }

            if (configuredOnTokenValidated is not null)
            {
                await configuredOnTokenValidated(context);
            }
        };
        options.Events.OnAuthenticationFailed = async context =>
        {
            Debug.WriteLine("Authentication failed: " + context.Exception.Message);
            if (configuredOnAuthenticationFailed is not null)
            {
                await configuredOnAuthenticationFailed(context);
            }
        };
    }

    public static IApplicationBuilder UseTokenHandler(this IApplicationBuilder app)
    {
        app.UseMiddleware<AuthenticationHeaderSubstitutionMiddleware>();
        return app;
    }
}
