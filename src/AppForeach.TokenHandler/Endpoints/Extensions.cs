using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Options.Validators;
using AppForeach.TokenHandler.Services;
using AppForeach.TokenHandler.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Endpoints;

internal static class Extensions
{
    // The methods answered with 405 on the token handler paths when not mapped there, instead of falling through to
    // the host's other routes (e.g. a YARP catch-all that would forward them with the user's access token).
    // OPTIONS is left out so CORS preflight keeps working.
    private static readonly string[] CommonMethods =
        [HttpMethods.Get, HttpMethods.Post, HttpMethods.Put, HttpMethods.Patch, HttpMethods.Delete, HttpMethods.Head];

    private static readonly AuthorizationPolicy SessionPolicy =
        new AuthorizationPolicyBuilder(TokenHandlerSessionDefaults.AuthenticationScheme).RequireAuthenticatedUser().Build();

    /// <summary>
    /// Maps the token handler endpoints (login, logout, user info) under <see cref="EndpointOptions.RoutePrefix"/>.
    /// Called by <see cref="ConfigurationExtensions.UseTokenHandler"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The options have a null prefix, an empty path, or two paths that are the same.</exception>
    internal static RouteGroupBuilder MapTokenHandlerEndpoints(this IEndpointRouteBuilder endpoints, EndpointOptions options)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(options);
        var validator = endpoints.ServiceProvider.GetService<IValidateOptions<EndpointOptions>>() ?? new EndpointOptionsValidator();
        var validation = validator.Validate(Microsoft.Extensions.Options.Options.DefaultName, options);
        if (validation.Failed)
            throw new InvalidOperationException(string.Join(" ", validation.Failures));

        var group = endpoints.MapGroup(options.RoutePrefix);

        // Login and logout must work for anonymous users, even when the host sets a fallback authorization policy.
        group.MapGet(options.LoginPath, (HttpContext context, string? returnUrl, [FromServices] ILoginService service) =>
                service.LoginAsync(context, returnUrl))
            .WithName(EndpointRouteName(options.RoutePrefix, "Login"))
            .AllowAnonymous();
        MapOtherMethodsNotAllowed(group, options.LoginPath, HttpMethods.Get);

        // POST only: a form post from the frontend. GET would let another site log users out with a link or an image;
        // a cross-site POST carries no SameSite=Lax session cookie, so it ends no session.
        group.MapPost(options.LogoutPath, (HttpContext context, [FromServices] ILogoutService service) =>
                service.LogoutAsync(context))
            .WithName(EndpointRouteName(options.RoutePrefix, "Logout"))
            .AllowAnonymous();
        MapOtherMethodsNotAllowed(group, options.LogoutPath, HttpMethods.Post);

        // Requires a token handler session (not the ASP.NET auth cookie), answering 401 without one.
        group.MapGet(options.UserInfoPath, (HttpContext context, [FromServices] IUserInfoService service) =>
                service.GetUserInfoAsync(context))
            .WithName(EndpointRouteName(options.RoutePrefix, "UserInfo"))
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

    /// <summary>
    /// Endpoint names must be unique in an app, so they include the route prefix unless it is the default
    /// <c>/TokenHandler</c>: <c>TokenHandler.Login</c>, or e.g. <c>TokenHandler[/bff].Login</c>.
    /// </summary>
    private static string EndpointRouteName(string routePrefix, string endpoint)
    {
        var routeKey = routePrefix.Trim('/');
        return string.Equals(routeKey, "TokenHandler", StringComparison.OrdinalIgnoreCase)
            ? $"TokenHandler.{endpoint}"
            : $"TokenHandler[/{routeKey}].{endpoint}";
    }
}

