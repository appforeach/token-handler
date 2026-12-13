using AppForeach.TokenExchange.Options;
using AppForeach.TokenExchange.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppForeach.TokenExchange.Extensions;

public static class TokenExchangeConfigurationExtensions
{
    /// <summary>
    /// Name of the <see cref="HttpClient"/> that calls the token endpoint.
    /// </summary>
    public const string TokenExchangeHttpClientName = "TokenExchange";

    /// <summary>
    /// Registers <see cref="ITokenExchangeService"/> and <see cref="TokenExchangeDelegatingHandler"/>.
    /// Settings come from <see cref="TokenExchangeOptions"/>; pass <paramref name="configure"/> or configure the options yourself.
    /// </summary>
    public static IServiceCollection AddTokenExchange(this IServiceCollection services, Action<TokenExchangeOptions>? configure = null)
    {
        var options = services.AddOptions<TokenExchangeOptions>();
        if (configure is not null)
        {
            options.Configure(configure);
        }

        services.AddHttpClient(TokenExchangeHttpClientName);
        services.AddHttpContextAccessor();
        services.TryAddScoped<ITokenExchangeService, TokenExchangeService>();
        services.TryAddTransient<TokenExchangeDelegatingHandler>();

        return services;
    }
}
