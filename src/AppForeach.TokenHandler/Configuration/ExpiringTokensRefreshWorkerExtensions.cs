using AppForeach.TokenHandler.Tokens.Refresh;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AppForeach.TokenHandler.Configuration;

public static class ExpiringTokensRefreshWorkerExtensions
{
    /// <summary>
    /// Registers the refresh infrastructure and hosted worker when
    /// <see cref="TokenHandlerOptions.BackgroundRefreshOptions"/> has Enabled set to true.
    /// A BFF can register this alongside <see cref="TokenHandlerExtensions.AddTokenHandler"/>
    /// using the same Redis, identity provider and token lifetime settings.
    /// </summary>
    public static IServiceCollection AddExpiringTokensRefreshWorker(
        this IServiceCollection services,
        Action<TokenHandlerOptions> configureOptions)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configureOptions);

        var options = new TokenHandlerOptions();
        configureOptions(options);
        if (!options.BackgroundRefreshOptions.Enabled
            || services.Any(descriptor => descriptor.ServiceType == typeof(IHostedService)
                && descriptor.ImplementationType == typeof(BackgroundTokenRefreshHostedService)))
        {
            return services;
        }

        services.AddExpiringTokensRefreshInfrastructure(configureOptions);
        services.AddHostedService<BackgroundTokenRefreshHostedService>();
        return services;
    }
}
