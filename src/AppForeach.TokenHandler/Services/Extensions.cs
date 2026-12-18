using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppForeach.TokenHandler.Services;

internal static class Extensions
{
    internal static IServiceCollection AddServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<SessionStore>();
        services.TryAddSingleton<ITicketStorageService, TicketStorageService>();
        services.TryAddSingleton<ISessionService, SessionService>();
        services.TryAddSingleton<ITokenStorageService, TokenStorageService>();
        services.TryAddSingleton<ITokenService, TokenService>();
        services.TryAddSingleton<IBackgroundTokenRefreshService, BackgroundTokenRefreshService>();

        return services;
    }
}
