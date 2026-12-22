using AppForeach.TokenHandler.Authentication;
using AppForeach.TokenHandler.Configuration.Extensions;
using AppForeach.TokenHandler.Configuration.Options;
using AppForeach.TokenHandler.BackgroundWorker.Options;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.BackgroundWorker;

public static class ExpiringTokensRefreshWorkerExtensions
{
    internal static bool IsEnabled(IConfiguration configuration) =>
        configuration.GetValue<bool>($"{ExpiringTokensRefreshWorkerOptions.SectionName}:{nameof(ExpiringTokensRefreshWorkerOptions.Enabled)}");

    public static IServiceCollection AddExpiringTokensRefreshWorker(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        if (!IsEnabled(configuration))
        {
            return services;
        }

        var refreshWorkerSection = configuration.GetSection(ExpiringTokensRefreshWorkerOptions.SectionName);
        var refreshWorkerOptions = refreshWorkerSection.Get<ExpiringTokensRefreshWorkerOptions>();

        services.Configure<ExpiringTokensRefreshWorkerOptions>(refreshWorkerSection);

        services.AddExpiringTokensRefreshInfrastructure(options =>
        {
            options.AccessTokenOptions.RefreshBeforeExpirationInMinutes = refreshWorkerOptions?.RefreshBeforeExpirationInMinutes ?? TimeSpan.FromMinutes(5);
            options.RefreshTokenOptions.AbsoluteExpirationInMinutes = refreshWorkerOptions?.AbsoluteExpirationInMinutes ?? TimeSpan.Zero;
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

        services.AddHostedService<ExpiringTokensRefreshWorker>();
        return services;
    }
}
