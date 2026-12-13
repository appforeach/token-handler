using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Middleware;
using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Endpoints;

/// <summary>
/// Handlers of the endpoints mapped by <see cref="TokenHandlerEndpointRouteBuilderExtensions.MapTokenHandlerEndpoints"/>.
/// </summary>
internal static class TokenHandlerEndpoints
{
    /// <summary>Endpoint names for the default route prefix; see <see cref="EndpointName"/>.</summary>
    public const string AuthorizeEndpointName = "TokenHandler.Authorize";
    public const string LogoutEndpointName = "TokenHandler.Logout";
    public const string UserInfoEndpointName = "TokenHandler.UserInfo";

    private const string DefaultRouteKey = "TokenHandler";
    private const string CookieScheme = "Cookies";
    private const string OidcScheme = "oidc";
    private const string Home = "/";

    /// <summary>
    /// Endpoint names must be unique in an app, so they include the route prefix unless it is the default
    /// <c>/TokenHandler</c>: <c>TokenHandler.Authorize</c>, or e.g. <c>TokenHandler[/bff].Authorize</c>.
    /// </summary>
    public static string EndpointName(string routePrefix, string endpoint)
    {
        var routeKey = routePrefix.Trim('/');
        return string.Equals(routeKey, DefaultRouteKey, StringComparison.OrdinalIgnoreCase)
            ? $"{DefaultRouteKey}.{endpoint}"
            : $"{DefaultRouteKey}[/{routeKey}].{endpoint}";
    }

    /// <summary>Starts the OIDC code flow; <c>OnTokenValidated</c> creates the session when Keycloak redirects back.</summary>
    public static ChallengeHttpResult Authorize(string? returnUrl)
    {
        var properties = new AuthenticationProperties
        {
            // Only paths on this site, so the login can't be used to send the user somewhere else.
            RedirectUri = IsLocalUrl(returnUrl) ? returnUrl : Home
        };

        return TypedResults.Challenge(properties, [OidcScheme]);
    }

    /// <summary>
    /// Removes the session (the one the request carries, by header or cookie, and the cookie's), deletes the cookie,
    /// signs out of the auth cookie and sends the browser to the identity provider's end-session endpoint. If that
    /// last step fails (e.g. the identity provider is unreachable), the local logout still completes.
    /// </summary>
    public static async Task<Results<EmptyHttpResult, RedirectHttpResult>> Logout(
        HttpContext httpContext,
        [FromServices] ITokenStorageService tokenStorage,
        [FromServices] ILoggerFactory loggerFactory,
        [FromServices] IOptions<TokenHandlerOptions> tokenHandlerOptions)
    {
        var cookieName = tokenHandlerOptions.Value.AuthenticationCookieName;
        var sessionIds = new HashSet<string>(StringComparer.Ordinal);

        // The middleware has replaced a session-carrying Authorization header by now; it keeps the id in Items.
        if (TokenHandlerSessionId.Resolve(httpContext, cookieName) is { } requestSessionId)
        {
            sessionIds.Add(requestSessionId);
        }

        var hasSessionCookie = httpContext.Request.Cookies.TryGetValue(cookieName, out var cookieSessionId)
            && !string.IsNullOrWhiteSpace(cookieSessionId);
        if (hasSessionCookie)
        {
            sessionIds.Add(cookieSessionId!);
        }

        foreach (var sessionId in sessionIds)
        {
            await tokenStorage.RemoveAsync(sessionId);
        }

        if (hasSessionCookie)
        {
            httpContext.Response.Cookies.Delete(cookieName);
        }

        await httpContext.SignOutAsync(CookieScheme);

        try
        {
            // Redirects to the end-session endpoint (with id_token_hint from the auth cookie), which ends the SSO session
            // and returns through /signout-callback-oidc to RedirectUri.
            await httpContext.SignOutAsync(OidcScheme, new AuthenticationProperties { RedirectUri = Home });
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            loggerFactory.CreateLogger(typeof(TokenHandlerEndpoints)).LogWarning(exception,
                "Signing out at the identity provider failed; the local session was removed, the identity provider session may remain.");
            return TypedResults.Redirect(Home);
        }

        // Keep the identity provider's redirect; only redirect home if the OIDC handler didn't set one.
        return string.IsNullOrEmpty(httpContext.Response.Headers.Location)
            ? TypedResults.Redirect(Home)
            : TypedResults.Empty;
    }

    // Placeholder.
    public static ContentHttpResult UserInfo() => TypedResults.Text("TBD");

    /// <summary>A path on this site (<c>/...</c>), not a protocol-relative (<c>//host</c>, <c>/\host</c>) or absolute URL.</summary>
    internal static bool IsLocalUrl(string? url)
    {
        if (string.IsNullOrEmpty(url) || url[0] != '/')
        {
            return false;
        }

        if (url.Length == 1)
        {
            return true;
        }

        return url[1] != '/' && url[1] != '\\' && !url.Any(char.IsControl);
    }
}
