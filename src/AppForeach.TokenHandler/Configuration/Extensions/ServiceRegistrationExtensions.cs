using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Tokens;
using AppForeach.TokenHandler.Tokens.Refresh;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppForeach.TokenHandler.Configuration.Extensions;

internal static class ServiceRegistrationExtensions
{
    internal static IServiceCollection AddServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<SessionStore>();
        services.TryAddSingleton<ITicketStorageService, TicketStorageService>();
        services.TryAddSingleton<ISessionService, SessionService>();
        services.TryAddSingleton<ISessionLockService, SessionLockService>();
        services.TryAddSingleton<ITokenStorageService, TokenStorageService>();
        services.TryAddSingleton<ITokenService, TokenService>();
        services.TryAddSingleton<IBackgroundTokenRefreshService, BackgroundTokenRefreshService>();

        return services;
    }
}
