using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Endpoints;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AppForeach.TokenHandler.Extensions;

public static class TokenHandlerEndpointRouteBuilderExtensions
{
    // The methods answered with 405 on the token handler paths when not mapped there, instead of falling through to
    // the host's other routes (e.g. a YARP catch-all that would forward them with the user's access token).
    // OPTIONS is left out so CORS preflight keeps working.
    private static readonly string[] CommonMethods =
        [HttpMethods.Get, HttpMethods.Post, HttpMethods.Put, HttpMethods.Patch, HttpMethods.Delete, HttpMethods.Head];

    private static readonly AuthorizationPolicy SessionPolicy =
        new AuthorizationPolicyBuilder(TokenHandlerSessionDefaults.AuthenticationScheme).RequireAuthenticatedUser().Build();

    /// <summary>
    /// Maps the token handler endpoints (login, logout, user info) under <see cref="TokenHandlerEndpointOptions.RoutePrefix"/>.
    /// Call it after <see cref="ConfigurationExtensions.UseTokenHandler"/>; it needs the services registered by
    /// <see cref="ConfigurationExtensions.AddTokenHandler"/>, and <c>UseAuthorization()</c> after <c>UseRouting()</c>
    /// when the host calls <c>UseRouting()</c> itself.
    /// </summary>
    /// <returns>
    /// The route group, so the host can add its own conventions (CORS, rate limiting, OpenAPI, authorization).
    /// Login and logout always allow anonymous users, so authorization added to the group applies to user info only,
    /// on top of the token handler session it always requires.
    /// Conventions enforced by middleware take effect only if that middleware runs after <c>UseRouting</c>: a host that
    /// calls <c>UseRouting()</c> itself must also call <c>UseAuthorization()</c> (and <c>UseCors()</c>, ...) after it.
    /// </returns>
    /// <exception cref="ArgumentException">The options have a null prefix, an empty path, or two paths that are the same.</exception>
    public static RouteGroupBuilder MapTokenHandlerEndpoints(this IEndpointRouteBuilder endpoints, Action<TokenHandlerEndpointOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var options = new TokenHandlerEndpointOptions();
        configure?.Invoke(options);
        Validate(options);

        var group = endpoints.MapGroup(options.RoutePrefix);

        // Login and logout must work for anonymous users, even when the host sets a fallback authorization policy.
        // AllowAnonymous goes on these two only: on the group it would override any RequireAuthorization the host adds.
        group.MapGet(options.AuthorizePath, TokenHandlerEndpoints.Authorize)
            .WithName(TokenHandlerEndpoints.EndpointName(options.RoutePrefix, "Authorize"))
            .AllowAnonymous();
        MapOtherMethodsNotAllowed(group, options.AuthorizePath, HttpMethods.Get);

        // GET for a full-page navigation, POST so a form or fetch can log out.
        group.MapMethods(options.LogoutPath, [HttpMethods.Get, HttpMethods.Post], TokenHandlerEndpoints.Logout)
            .WithName(TokenHandlerEndpoints.EndpointName(options.RoutePrefix, "Logout"))
            .AllowAnonymous();
        MapOtherMethodsNotAllowed(group, options.LogoutPath, HttpMethods.Get, HttpMethods.Post);

        // Requires a token handler session (not the ASP.NET auth cookie), answering 401 without one.
        group.MapGet(options.UserInfoPath, TokenHandlerEndpoints.UserInfo)
            .WithName(TokenHandlerEndpoints.EndpointName(options.RoutePrefix, "UserInfo"))
            .RequireAuthorization(SessionPolicy);
        MapOtherMethodsNotAllowed(group, options.UserInfoPath, HttpMethods.Get);

        return group;
    }

    private static void MapOtherMethodsNotAllowed(RouteGroupBuilder group, string path, params string[] allowedMethods)
    {
        var allow = string.Join(", ", allowedMethods);

        group.MapMethods(path, CommonMethods.Except(allowedMethods).ToArray(), (HttpContext context) =>
            {
                context.Response.Headers.Allow = allow;
                return TypedResults.StatusCode(StatusCodes.Status405MethodNotAllowed);
            })
            .AllowAnonymous()
            .ExcludeFromDescription();
    }

    private static void Validate(TokenHandlerEndpointOptions options)
    {
        if (options.RoutePrefix is null)
        {
            throw new ArgumentException($"{nameof(TokenHandlerEndpointOptions)}.{nameof(options.RoutePrefix)} must not be null.", nameof(options));
        }

        (string Name, string Path)[] paths =
        [
            (nameof(options.AuthorizePath), options.AuthorizePath),
            (nameof(options.LogoutPath), options.LogoutPath),
            (nameof(options.UserInfoPath), options.UserInfoPath)
        ];

        foreach (var (name, path) in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException($"{nameof(TokenHandlerEndpointOptions)}.{name} must not be empty.", nameof(options));
            }
        }

        var clash = paths
            .GroupBy(entry => entry.Path.Trim('/'), StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (clash is not null)
        {
            throw new ArgumentException(
                $"{nameof(TokenHandlerEndpointOptions)}.{string.Join(" and ", clash.Select(entry => entry.Name))} are the same path '{clash.Key}'.",
                nameof(options));
        }
    }
}
