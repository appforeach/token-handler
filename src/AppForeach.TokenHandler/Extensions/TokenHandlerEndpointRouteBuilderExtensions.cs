using AppForeach.TokenHandler.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AppForeach.TokenHandler.Extensions;

public static class TokenHandlerEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps the token handler endpoints (login, logout, user info) under <see cref="TokenHandlerEndpointOptions.RoutePrefix"/>.
    /// Call it after <see cref="ConfigurationExtensions.UseTokenHandler"/>; it needs the services registered by
    /// <see cref="ConfigurationExtensions.AddTokenHandler"/>.
    /// </summary>
    /// <returns>The route group, so the host can add its own conventions (CORS, rate limiting, OpenAPI).</returns>
    public static RouteGroupBuilder MapTokenHandlerEndpoints(this IEndpointRouteBuilder endpoints, Action<TokenHandlerEndpointOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var options = new TokenHandlerEndpointOptions();
        configure?.Invoke(options);

        // Login and logout must work for anonymous users, even when the host sets a fallback authorization policy.
        var group = endpoints.MapGroup(options.RoutePrefix)
            .AllowAnonymous();

        group.MapGet(options.AuthorizePath, TokenHandlerEndpoints.Authorize)
            .WithName(TokenHandlerEndpoints.AuthorizeEndpointName);

        // GET for a full-page navigation, POST so a form or fetch can log out; any other method falls through
        // to the host's other routes (e.g. a YARP catch-all).
        group.MapMethods(options.LogoutPath, [HttpMethods.Get, HttpMethods.Post], TokenHandlerEndpoints.Logout)
            .WithName(TokenHandlerEndpoints.LogoutEndpointName);

        group.MapGet(options.UserInfoPath, TokenHandlerEndpoints.UserInfo)
            .WithName(TokenHandlerEndpoints.UserInfoEndpointName);

        return group;
    }
}
