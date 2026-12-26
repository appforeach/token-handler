using AppForeach.TokenHandler.Configuration;
using AppForeach.TokenHandler.Keycloak;
using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Tokens.Refresh;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppForeach.TokenHandler.Tokens.Extensions;

internal static class TokenRegistrationExtensions
{
    internal static IServiceCollection AddTokenServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<SessionLifecycle>();
        services.TryAddSingleton<IKeycloakClient, KeycloakClient>();
        services.TryAddSingleton<ITokenService, TokenService>();
        services.TryAddSingleton<IDateTimeProvider, DateTimeProvider>();
        services.AddHttpClient(TokenHandlerExtensions.TokenHandlerHttpClientName);
        services.TryAddSingleton<IBackgroundTokenRefreshService, BackgroundTokenRefreshService>();

        return services;
    }
}
