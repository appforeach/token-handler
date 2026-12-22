using AppForeach.TokenHandler.Authentication;
using AppForeach.TokenHandler.Tokens.Refresh;
using AppForeach.TokenHandler.Tokens.Refresh.Options;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Configuration;

public static class ExpiringTokensRefreshWorkerExtensions
{
    /// <summary>
    /// Registers the token refresh worker when enabled in configuration.
    /// In a BFF, call this after <see cref="TokenHandlerExtensions.AddTokenHandler"/>
    /// to reuse its token handler settings. If the BFF's hosted refresh service is enabled, this call is a no-op.
    /// In a standalone host, the worker registers its own infrastructure.
    /// </summary>
    public static IServiceCollection AddExpiringTokensRefreshWorker(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var refreshWorkerSection = configuration.GetSection(ExpiringTokensRefreshWorkerOptions.SectionName);
        if (!refreshWorkerSection.GetValue<bool>(nameof(ExpiringTokensRefreshWorkerOptions.Enabled))
            || services.Any(descriptor => descriptor.ServiceType == typeof(IHostedService)
                && descriptor.ImplementationType == typeof(BackgroundTokenRefreshHostedService)))
        {
            return services;
        }

        services.Configure<ExpiringTokensRefreshWorkerOptions>(refreshWorkerSection);

        // The BFF has already configured shared infrastructure and named OIDC options.
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(TokenHandlerOpenIdConnectEvents)))
        {
            var refreshWorkerOptions = refreshWorkerSection.Get<ExpiringTokensRefreshWorkerOptions>()!;
            services.AddExpiringTokensRefreshInfrastructure(options =>
            {
                options.AccessTokenOptions.RefreshBeforeExpirationInMinutes = refreshWorkerOptions.RefreshBeforeExpirationInMinutes;
                options.RefreshTokenOptions.AbsoluteExpirationInMinutes = refreshWorkerOptions.AbsoluteExpirationInMinutes;
                options.CacheOptions.RedisConnectionString = configuration.GetValue<string>("Redis:ConnectionString") ?? string.Empty;
                options.ConfigureOidcOptions = oidcOptions =>
                {
                    oidcOptions.Authority = configuration.GetValue<string>("Keycloak:Authority");
                    oidcOptions.ClientId = configuration.GetValue<string>("Keycloak:ClientId");
                    oidcOptions.ClientSecret = configuration.GetValue<string>("Keycloak:ClientSecret");
                };
            });

            services.AddOptions<OpenIdConnectOptions>(TokenHandlerDefaults.OidcScheme)
                .Configure<IOptions<TokenHandlerOptions>>((oidcOptions, tokenHandlerOptions) =>
                    tokenHandlerOptions.Value.ConfigureOidcOptions?.Invoke(oidcOptions));
        }

        services.AddOptions<TokenHandlerOptions>()
            .Configure<IOptions<ExpiringTokensRefreshWorkerOptions>>((options, workerOptions) =>
            {
                options.BackgroundRefreshOptions.Enabled = true;
                options.BackgroundRefreshOptions.PollingIntervalInMinutes = workerOptions.Value.PollingIntervalInMinutes;
            });

        services.AddHostedService<BackgroundTokenRefreshHostedService>();
        return services;
    }
}
