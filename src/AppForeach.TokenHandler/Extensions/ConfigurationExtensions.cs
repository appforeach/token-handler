using AppForeach.TokenHandler.Middleware;
using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Options.Validators;
using AppForeach.TokenHandler.Services;
using AppForeach.TokenHandler.Services.Date_Time_Provider;
using AppForeach.TokenHandler.Services.Expiring_Sessions_Refresh;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.StackExchangeRedis;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using StackExchange.Redis;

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
        services.AddOptions<TokenHandlerOptions>().Configure(configureOptions);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<TokenHandlerOptions>, CacheOptionsValidator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<TokenHandlerOptions>, OidcOptionsValidator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<TokenHandlerOptions>, PostLogoutRedirectUriValidator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<EndpointOptions>, EndpointOptionsValidator>());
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
        var tokenHandlerOptions = new TokenHandlerOptions();
        configureOptions(tokenHandlerOptions);

        services.AddExpiringTokensRefreshInfrastructure(configureOptions);
        services.AddHttpContextAccessor();
        services.TryAddSingleton<SessionStore>();
        services.TryAddSingleton<IConnectionMultiplexer>(serviceProvider => ConnectionMultiplexer.Connect(serviceProvider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value.CacheOptions.RedisConnectionString));
        services.AddDataProtection().SetApplicationName("AppForeach.TokenHandler");
        services.AddOptions<KeyManagementOptions>()
            .Configure<IOptions<TokenHandlerOptions>, IConnectionMultiplexer>((keyOptions, tokenHandlerOptions, redis) =>
            {
                keyOptions.XmlRepository = new RedisXmlRepository(() => redis.GetDatabase(), tokenHandlerOptions.Value.CacheOptions.DataProtectionKeysRedisKey);
            });

        // Only the BFF logs users out; the refresh worker never revokes.
        services.TryAddSingleton<ITokenRevocationService, TokenRevocationService>();

        services.AddAuthentication(options =>
        {
            options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = "oidc";
            options.DefaultSignOutScheme = "oidc";
        })
        .AddCookie(options =>
        {
            options.LoginPath = "/Account/Login/";
            options.Cookie.Name = tokenHandlerOptions.AuthenticationCookieName;
            options.SlidingExpiration = tokenHandlerOptions.CookieOptions.SlidingExpiration;
            options.Cookie.HttpOnly = tokenHandlerOptions.CookieOptions.Cookie.HttpOnly;
            options.Cookie.SecurePolicy = tokenHandlerOptions.CookieOptions.Cookie.SecurePolicy;
            options.Cookie.SameSite = tokenHandlerOptions.CookieOptions.Cookie.SameSite;
            options.Cookie.MaxAge = tokenHandlerOptions.CookieOptions.Cookie.MaxAge ?? tokenHandlerOptions.CookieOptions.ExpireTimeSpan;
            options.ExpireTimeSpan = tokenHandlerOptions.CookieOptions.ExpireTimeSpan;
        })
        .AddOpenIdConnect("oidc", options =>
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

            //TODO: decide what to do with this
            options.TokenValidationParameters ??= new TokenValidationParameters();
            options.TokenValidationParameters.NameClaimType = "preferred_username";
            options.TokenValidationParameters.RoleClaimType = "roles";

        })
        .AddScheme<AuthenticationSchemeOptions, TokenHandlerSessionAuthenticationHandler>(TokenHandlerSessionDefaults.AuthenticationScheme, configureOptions: null);

        services.AddOptions<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme)
            .PostConfigure<SessionStore>((cookieAuthenticationOptions, sessionStore) =>
                cookieAuthenticationOptions.SessionStore = sessionStore);

        services.AddOptions<OpenIdConnectOptions>("oidc")
            .Configure<IOptions<TokenHandlerOptions>>((options, tokenHandlerOptions) =>
            {
                tokenHandlerOptions.Value.ConfigureOidcOptions?.Invoke(options);
                options.Events = new TokenHandlerOpenIdConnectEvents();
            });

        services.AddAuthorization();

        return services;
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
