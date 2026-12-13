using AppForeach.TokenHandler.BackgroundWorker.Options;
using AppForeach.TokenHandler.Options;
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
            options.AccessTokenOptions.RefreshBeforeExpirationInMinutes = refreshWorkerOptions?.RefreshBeforeExpirationInMinutes ?? TimeSpan.FromMinutes(5);
            options.CacheOptions.RedisConnectionString = configuration.GetValue<string>("Redis:ConnectionString") ?? string.Empty;
        });

        services.AddHostedService<ExpiringTokensRefreshWorker>();
        return services;
    }
}
