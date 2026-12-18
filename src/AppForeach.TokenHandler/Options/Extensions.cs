using AppForeach.TokenHandler.Options.Validators;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Options;

internal static class Extensions
{
    public static IServiceCollection AddOptions(this IServiceCollection services, Action<TokenHandlerOptions> configureOptions)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configureOptions);

        services.AddOptions<TokenHandlerOptions>().Configure(configureOptions);
        services.TryAddSingleton<CacheOptionsValidator>();
        services.TryAddSingleton<OidcOptionsValidator>();
        services.TryAddSingleton<PostLogoutRedirectUriValidator>();
        services.TryAddSingleton<EndpointOptionsValidator>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<CacheOptions>, CacheOptionsValidator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<OpenIdConnectOptions>, OidcOptionsValidator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<TokenHandlerOptions>, TokenHandlerOptionsValidator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<EndpointOptions>, EndpointOptionsValidator>());

        return services;
    }
}
