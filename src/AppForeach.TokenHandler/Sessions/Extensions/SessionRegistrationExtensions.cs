using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppForeach.TokenHandler.Sessions.Extensions;

internal static class SessionRegistrationExtensions
{
    internal static IServiceCollection AddSessionServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<SessionStore>();
        services.TryAddSingleton<ITicketStorageService, TicketStorageService>();
        services.TryAddSingleton<ISessionService, SessionService>();
        services.TryAddSingleton<ISessionLockService, SessionLockService>();
        services.TryAddSingleton<ITokenStorageService, TokenStorageService>();

        return services;
    }
}
