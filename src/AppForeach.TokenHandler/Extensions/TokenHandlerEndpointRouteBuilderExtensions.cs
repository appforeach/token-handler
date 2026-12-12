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
    /// <returns>
    /// The route group, so the host can add its own conventions (CORS, rate limiting, OpenAPI, authorization).
    /// Login and logout always allow anonymous users, so authorization added to the group applies to user info only.
    /// Conventions enforced by middleware take effect only if that middleware runs after <c>UseRouting</c>: a host that
    /// calls <c>UseRouting()</c> itself must also call <c>UseAuthorization()</c> (and <c>UseCors()</c>, ...) after it.
    /// </returns>
    public static RouteGroupBuilder MapTokenHandlerEndpoints(this IEndpointRouteBuilder endpoints, Action<TokenHandlerEndpointOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var options = new TokenHandlerEndpointOptions();
        configure?.Invoke(options);

        var group = endpoints.MapGroup(options.RoutePrefix);

        // Login and logout must work for anonymous users, even when the host sets a fallback authorization policy.
        // AllowAnonymous goes on these two only: on the group it would override any RequireAuthorization the host adds.
        group.MapGet(options.AuthorizePath, TokenHandlerEndpoints.Authorize)
            .WithName(TokenHandlerEndpoints.AuthorizeEndpointName)
            .AllowAnonymous();

        // GET for a full-page navigation, POST so a form or fetch can log out; any other method falls through
        // to the host's other routes (e.g. a YARP catch-all).
        group.MapMethods(options.LogoutPath, [HttpMethods.Get, HttpMethods.Post], TokenHandlerEndpoints.Logout)
            .WithName(TokenHandlerEndpoints.LogoutEndpointName)
            .AllowAnonymous();

        group.MapGet(options.UserInfoPath, TokenHandlerEndpoints.UserInfo)
            .WithName(TokenHandlerEndpoints.UserInfoEndpointName);

        return group;
    }
}
