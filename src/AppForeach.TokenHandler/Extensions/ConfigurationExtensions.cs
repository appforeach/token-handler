using AppForeach.TokenHandler.Endpoints;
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
        // Only the BFF logs users out; the refresh worker never revokes.
        services.TryAddSingleton<ITokenRevocationService, TokenRevocationService>();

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

           // The tokens live only in token storage; saving them would put a copy in the auth cookie, i.e. the browser.
           // Logout takes id_token_hint from the session instead (OnRedirectToIdentityProviderForSignOut below).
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
        var configuredOnRedirectToIdentityProviderForSignOut = configuredEvents.OnRedirectToIdentityProviderForSignOut;
        options.Events = configuredEvents;
        options.Events.OnRedirectToIdentityProviderForSignOut = async context =>
        {
            // Logout passes the session's stored ID token in Parameters, which (unlike Items) are not serialized into
            // the protected state that travels through the browser.
            if (context.Properties?.GetParameter<string>(TokenHandlerEndpoints.IdTokenHintParameter) is { Length: > 0 } idToken)
            {
                context.ProtocolMessage.IdTokenHint = idToken;
            }

            if (configuredOnRedirectToIdentityProviderForSignOut is not null)
            {
                await configuredOnRedirectToIdentityProviderForSignOut(context);
            }
        };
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

    /// <summary>
    /// Adds the token handler to the request pipeline: the middleware that swaps the session cookie for the access
    /// token, and the token handler endpoints (login, logout, user info) at the routes in
    /// <see cref="TokenHandlerOptions.EndpointOptions"/>. Call it once, after <c>UseRouting()</c> and
    /// <c>UseAuthorization()</c> when the host calls <c>UseRouting()</c> itself, and before <c>MapReverseProxy()</c>.
    /// It needs the services registered by <see cref="AddTokenHandler"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The endpoint routes are invalid (a null prefix, an empty path, or two paths that are the same), or required
    /// Redis or OIDC settings are missing.
    /// </exception>
    public static WebApplication UseTokenHandler(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseMiddleware<SessionTokenMiddleware>();

        var endpointOptions = app.Services.GetRequiredService<IOptions<TokenHandlerOptions>>().Value.EndpointOptions;
        app.MapTokenHandlerEndpoints(endpointOptions);

        return app;
    }
}
