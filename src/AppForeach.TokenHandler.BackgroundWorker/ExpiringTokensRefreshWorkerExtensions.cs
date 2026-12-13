using AppForeach.TokenHandler.Extensions;

namespace AppForeach.TokenHandler.BackgroundWorker;

public static class ExpiringTokensRefreshWorkerExtensions
{
    public static IServiceCollection AddExpiringTokensRefreshWorker(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var refreshWorkerSection = configuration.GetSection(ExpiringTokensRefreshWorkerOptions.SectionName);
        var refreshWorkerOptions = refreshWorkerSection.Get<ExpiringTokensRefreshWorkerOptions>();

        services.Configure<ExpiringTokensRefreshWorkerOptions>(refreshWorkerSection);

        services.AddExpiringTokensRefreshInfrastructure(options =>
        {
            options.OidcOptions.Authority = configuration.GetValue<string>("Keycloak:Authority");
            options.OidcOptions.ClientId = configuration.GetValue<string>("Keycloak:ClientId");
            options.OidcOptions.ClientSecret = configuration.GetValue<string>("Keycloak:ClientSecret");
            options.RefreshBeforeExpirationInMinutes = refreshWorkerOptions?.RefreshBeforeExpirationInMinutes ?? TokenHandlerOptions.Default.RefreshBeforeExpirationInMinutes;
            options.RedisConnectionString = configuration.GetValue<string>("Redis:ConnectionString") ?? TokenHandlerOptions.Default.RedisConnectionString;
        });

        services.AddHostedService<ExpiringTokensRefreshWorker>();
        return services;
    }
}
