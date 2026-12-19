using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Services;
using AppForeach.TokenHandler.Extensions;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppForeach.TokenHandler.Endpoints;

internal static class Extensions
{
    internal static IServiceCollection AddEndpointsServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddScoped<ILoginService, LoginService>();
        services.TryAddScoped<ILogoutService, LogoutService>();
        services.TryAddScoped<IUserInfoService, UserInfoService>();

        return services;
    }

    // The methods answered with 405 on the token handler paths when not mapped there, instead of falling through to
    // the host's other routes (e.g. a YARP catch-all that would forward them with the user's access token).
    // OPTIONS is left out so CORS preflight keeps working.
    private static readonly string[] CommonMethods =
        [HttpMethods.Get, HttpMethods.Post, HttpMethods.Put, HttpMethods.Patch, HttpMethods.Delete, HttpMethods.Head];

    private static readonly AuthorizationPolicy SessionPolicy =
        new AuthorizationPolicyBuilder(CookieAuthenticationDefaults.AuthenticationScheme).RequireAuthenticatedUser().Build();

    /// <summary>
    /// Maps the token handler endpoints (login, logout, user info) under <see cref="EndpointOptions.RoutePrefix"/>.
    /// Called by <see cref="ConfigurationExtensions.UseTokenHandler"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The options have a null prefix, an empty path, or two paths that are the same.</exception>
    internal static WebApplication MapTokenHandlerEndpoints(this WebApplication app, EndpointOptions options)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(options);

        var routePrefix = options.RoutePrefix.TrimEnd('/');
        var routeNamePrefix = options.RoutePrefix.Trim('/') + ".";
        var loginRoute = $"{routePrefix}/{options.LoginPath.TrimStart('/')}";
        var logoutRoute = $"{routePrefix}/{options.LogoutPath.TrimStart('/')}";
        var userInfoRoute = $"{routePrefix}/{options.UserInfoPath.TrimStart('/')}";

        app.MapGet(loginRoute, (HttpContext context, ILoginService loginService) =>
            {
                var returnUrl = context.Request.Query["returnUrl"].FirstOrDefault();
                return loginService.LoginAsync(context, returnUrl);
            })
            .WithName(routeNamePrefix + options.LoginPath.Trim('/'))
            .AllowAnonymous();
        app.MapOtherMethodsNotAllowed(loginRoute, HttpMethods.Get);

        app.MapPost(logoutRoute, (HttpContext context, ILogoutService logoutService) =>
            {
                return logoutService.LogoutAsync(context);
            })
            .WithName(routeNamePrefix + options.LogoutPath.Trim('/'))
            .AllowAnonymous();
        app.MapOtherMethodsNotAllowed(logoutRoute, HttpMethods.Post);

        app.MapGet(userInfoRoute, (HttpContext context, IUserInfoService userInfoService) =>
            {
                return userInfoService.GetUserInfoAsync(context);
            })
            .WithName(routeNamePrefix + options.UserInfoPath.Trim('/'))
            .RequireAuthorization(SessionPolicy)
            .DisableCookieRedirect();
        app.MapOtherMethodsNotAllowed(userInfoRoute, HttpMethods.Get);

        return app;
    }

    private static void MapOtherMethodsNotAllowed(this IEndpointRouteBuilder endpoints, string path, params string[] allowedMethods)
    {
        var allow = string.Join(", ", allowedMethods);

        endpoints.MapMethods(path, CommonMethods.Except(allowedMethods).ToArray(), (HttpContext context) =>
            {
                context.Response.Headers.Allow = allow;
                return TypedResults.StatusCode(StatusCodes.Status405MethodNotAllowed);
            })
            .AllowAnonymous()
            .ExcludeFromDescription();
    }
}

