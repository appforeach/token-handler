using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Endpoints;
using AppForeach.TokenHandler.Options.Validators;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Extensions;

//TODO: Map each endpoint to separate service class aka LoginService, LogoutService, UserInfoService (use servioce provider to resovle them)
//TODO: Swtich to default path Authorize => Login, update frontend
internal static class TokenHandlerEndpointRouteBuilderExtensions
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
        group.MapGet(options.AuthorizePath, TokenHandlerEndpoints.Authorize)
            .WithName(TokenHandlerEndpoints.EndpointName(options.RoutePrefix, "Authorize"))
            .AllowAnonymous();
        MapOtherMethodsNotAllowed(group, options.AuthorizePath, HttpMethods.Get);

        // POST only: a form post from the frontend. GET would let another site log users out with a link or an image;
        // a cross-site POST carries no SameSite=Lax session cookie, so it ends no session.
        group.MapPost(options.LogoutPath, TokenHandlerEndpoints.Logout)
            .WithName(TokenHandlerEndpoints.EndpointName(options.RoutePrefix, "Logout"))
            .AllowAnonymous();
        MapOtherMethodsNotAllowed(group, options.LogoutPath, HttpMethods.Post);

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
}
