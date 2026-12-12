using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace AppForeach.TokenHandler.Endpoints;

/// <summary>
/// Handlers of the endpoints mapped by <see cref="TokenHandlerEndpointRouteBuilderExtensions.MapTokenHandlerEndpoints"/>.
/// </summary>
internal static class TokenHandlerEndpoints
{
    public const string AuthorizeEndpointName = "TokenHandler.Authorize";
    public const string LogoutEndpointName = "TokenHandler.Logout";
    public const string UserInfoEndpointName = "TokenHandler.UserInfo";

    private const string CookieScheme = "Cookies";
    private const string OidcScheme = "oidc";

    /// <summary>Starts the OIDC code flow; <c>OnTokenValidated</c> creates the session when Keycloak redirects back.</summary>
    public static ChallengeHttpResult Authorize(string? returnUrl)
    {
        var properties = new AuthenticationProperties
        {
            RedirectUri = string.IsNullOrEmpty(returnUrl) ? "/" : returnUrl
        };

        return TypedResults.Challenge(properties, [OidcScheme]);
    }

    public static async Task<RedirectHttpResult> Logout(HttpContext httpContext, [FromServices] ITokenStorageService tokenStorage)
    {
        if (httpContext.Request.Cookies.TryGetValue(ConfigurationExtensions.AuthenticationCookieName, out var sessionId)
            && !string.IsNullOrWhiteSpace(sessionId))
        {
            await tokenStorage.RemoveAsync(sessionId);
            httpContext.Response.Cookies.Delete(ConfigurationExtensions.AuthenticationCookieName);
        }

        await httpContext.SignOutAsync(CookieScheme);
        await httpContext.SignOutAsync(OidcScheme, new AuthenticationProperties
        {
            RedirectUri = "/"
        });

        // This redirect replaces the one to Keycloak's end-session endpoint set by the OIDC sign-out,
        // so the Keycloak session survives. Task 6 in docs/BACKLOG.md fixes it.
        return TypedResults.Redirect("/");
    }

    // Placeholder.
    public static Ok<string> UserInfo() => TypedResults.Ok("TBD");
}
