using AppForeach.TokenHandler.Authentication.Extensions;
using AppForeach.TokenHandler.Authentication.Options;
using AppForeach.TokenHandler.Authentication;
using AppForeach.TokenHandler.Caching.Extensions;
using AppForeach.TokenHandler.Caching.Options;
using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Sessions.Extensions;
using AppForeach.TokenHandler.Tokens.Extensions;
using AppForeach.TokenHandler.Tokens.Refresh;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Configuration;

public static class TokenHandlerExtensions
{
    /// <summary>
    /// Name of the <see cref="HttpClient"/> the token handler uses to call the token and revocation endpoints.
    /// </summary>
    public const string TokenHandlerHttpClientName = "TokenHandler";

    public static IServiceCollection AddExpiringTokensRefreshInfrastructure(this IServiceCollection services, Action<TokenHandlerOptions> configureOptions)
    {
        ArgumentNullException.ThrowIfNull(configureOptions);
        AddTokenHandlerOptions(services, configureOptions);

        var oidcConfiguration = services.FirstOrDefault(descriptor =>
            descriptor.ImplementationType == typeof(ConfigureTokenHandlerOidcOptions));
        if (oidcConfiguration is null)
        {
            services.AddSessionServices();
            services.AddTokenServices();
            services.AddCacheServices();
            services.AddEndpointsServices();
        }
        else
        {
            // Apply the shared OIDC configuration after the BFF scheme's defaults, including
            // when the worker was registered first.
            services.Remove(oidcConfiguration);
        }

        services.AddSingleton<IConfigureOptions<OpenIdConnectOptions>, ConfigureTokenHandlerOidcOptions>();
        return services;
    }

    public static IServiceCollection AddTokenHandler(this IServiceCollection services, Action<TokenHandlerOptions> configureOptions)
    {
        ArgumentNullException.ThrowIfNull(configureOptions);
        var tokenHandlerOptions = new TokenHandlerOptions();
        configureOptions(tokenHandlerOptions);

        services.AddTokenHandlerAuthentication(tokenHandlerOptions);
        services.AddExpiringTokensRefreshInfrastructure(configureOptions);
        if (tokenHandlerOptions.BackgroundRefreshOptions.Enabled)
        {
            services.AddHostedService<BackgroundTokenRefreshHostedService>();
        }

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
    /// The endpoint routes are invalid (a null prefix, an empty path or name, or two paths that are the same), or required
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

    private static void AddTokenHandlerOptions(IServiceCollection services, Action<TokenHandlerOptions> configureOptions)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configureOptions);

        services.AddOptions<TokenHandlerOptions>().Configure(options =>
        {
            var previousOidcConfiguration = options.ConfigureOidcOptions;
            configureOptions(options);
            if (previousOidcConfiguration is not null && options.ConfigureOidcOptions is not null
                && options.ConfigureOidcOptions != previousOidcConfiguration)
                options.ConfigureOidcOptions = previousOidcConfiguration + options.ConfigureOidcOptions;
        });
        services.TryAddSingleton<CacheOptionsValidator>();
        services.TryAddSingleton<OidcOptionsValidator>();
        services.TryAddSingleton<RedirectUriValidator>();
        services.TryAddSingleton<EndpointOptionsValidator>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<CacheOptions>, CacheOptionsValidator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<OpenIdConnectOptions>, OidcOptionsValidator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<TokenHandlerOptions>, TokenHandlerOptionsValidator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<EndpointOptions>, EndpointOptionsValidator>());
    }

    private sealed class ConfigureTokenHandlerOidcOptions(IOptions<TokenHandlerOptions> options)
        : IConfigureNamedOptions<OpenIdConnectOptions>
    {
        public void Configure(OpenIdConnectOptions oidcOptions) => Configure(Options.DefaultName, oidcOptions);

        public void Configure(string? name, OpenIdConnectOptions oidcOptions)
        {
            if (name == TokenHandlerDefaults.OidcScheme)
                options.Value.ConfigureOidcOptions?.Invoke(oidcOptions);
        }
    }
}
