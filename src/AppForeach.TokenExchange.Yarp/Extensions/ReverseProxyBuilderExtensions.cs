using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Yarp.ReverseProxy.Transforms;

namespace AppForeach.TokenExchange.Yarp.Extensions;

public static class ReverseProxyBuilderExtensions
{
    /// <summary>
    /// Adds <see cref="TokenExchangeTransform"/> to every route, so each proxied request carries a token
    /// exchanged for its destination. Requires <c>AddTokenExchange</c> (AppForeach.TokenExchange) for
    /// <see cref="AppForeach.TokenExchange.Services.ITokenExchangeService"/> and its options. Call it once.
    /// </summary>
    public static IReverseProxyBuilder AddTokenExchangeTransform(this IReverseProxyBuilder builder)
    {
        builder.Services.TryAddScoped<TokenExchangeTransform>();

        builder.AddTransforms(builderContext =>
        {
            // Resolved per request: the transform and the exchange service are scoped.
            builderContext.AddRequestTransform(transformContext =>
                transformContext.HttpContext.RequestServices
                    .GetRequiredService<TokenExchangeTransform>()
                    .ApplyAsync(transformContext));
        });

        return builder;
    }
}
