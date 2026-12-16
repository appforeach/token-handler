using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Endpoints;

/// <summary>
/// Handlers of the token handler endpoints, mapped by <see cref="ConfigurationExtensions.UseTokenHandler"/>.
/// </summary>
internal static class TokenHandlerEndpoints
{
    /// <summary>Endpoint names for the default route prefix; see <see cref="EndpointName"/>.</summary>
    public const string AuthorizeEndpointName = "TokenHandler.Authorize";
    public const string LogoutEndpointName = "TokenHandler.Logout";
    public const string UserInfoEndpointName = "TokenHandler.UserInfo";

    /// <summary>
    /// Key of the <see cref="AuthenticationProperties.Parameters"/> entry through which logout hands the session's stored ID token
    /// to the OIDC sign-out, which sends it as <c>id_token_hint</c>.
    /// </summary>
    internal const string IdTokenHintParameter = "TokenHandler.IdTokenHint";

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
    [AllowAnonymous]
    public static ChallengeHttpResult Authorize(string? returnUrl)
    {
        var properties = new AuthenticationProperties
        {
            // Only paths on this site, so the login can't be used to send the user somewhere else.
            RedirectUri = IsLocalUrl(returnUrl) ? returnUrl : Home
        };

        return TypedResults.Challenge(properties, [OidcScheme]);
    }

    /// <summary>How long logout waits for the identity provider to revoke the refresh token.</summary>
    internal static readonly TimeSpan RevocationTimeout = TimeSpan.FromSeconds(5);

    //TODO configure valid url for logut in idp

    /// <summary>
    /// Ends the session named by the configured cookie, in this order:
    /// <list type="number">
    /// <item>reads the session's tokens and revokes its refresh token at the identity provider (best effort: a failure
    /// or a timeout is logged as a warning);</item>
    /// <item>removes the session and deletes the cookie;</item>
    /// <item>signs out of the auth cookie;</item>
    /// <item>sends the browser to the identity provider's end-session endpoint with the stored ID token as
    /// <c>id_token_hint</c>, which returns through the signed-out callback to
    /// <see cref="TokenHandlerOptions.PostLogoutRedirectUri"/>.</item>
    /// </list>
    /// Without a session it calls nothing at the identity provider and redirects to the post-logout URL. If the
    /// end-session step fails (e.g. the identity provider is unreachable), the local logout still stands and the
    /// browser is redirected to the post-logout URL. The destination never comes from the request.
    /// </summary>
    [AllowAnonymous]
    public static async Task<Results<EmptyHttpResult, RedirectHttpResult>> Logout(
        HttpContext httpContext,
        [FromServices] ITokenStorageService tokenStorage,
        [FromServices] ITokenRevocationService tokenRevocation,
        [FromServices] ILoggerFactory loggerFactory,
        [FromServices] IOptions<TokenHandlerOptions> tokenHandlerOptions)
    {
        var options = tokenHandlerOptions.Value;
        var logger = loggerFactory.CreateLogger(typeof(TokenHandlerEndpoints));
        var postLogoutRedirectUri = options.PostLogoutRedirectUri;
        var cookieName = options.AuthenticationCookieName;
        var hasSessionCookie = !string.IsNullOrWhiteSpace(httpContext.Request.Cookies[cookieName]);
        var cookieAuthentication = await httpContext.AuthenticateAsync(CookieScheme);
        var sessionId = cookieAuthentication.GetSessionId();
        var tokens = sessionId is null ? null : await tokenStorage.GetAsync(sessionId, httpContext.RequestAborted);

        if (!string.IsNullOrWhiteSpace(tokens?.RefreshToken))
        {
            await RevokeRefreshTokenAsync(httpContext, tokenRevocation, tokens.RefreshToken, logger);
        }

        if (sessionId is not null)
        {
            await tokenStorage.RemoveAsync(sessionId);
        }
        if (hasSessionCookie)
        {
            httpContext.Response.Cookies.Delete(cookieName);
        }

        await httpContext.SignOutAsync(CookieScheme);

        if (tokens is null)
        {
            // No session to end at the identity provider; without an id_token_hint Keycloak would ask the user to confirm.
            return TypedResults.Redirect(postLogoutRedirectUri);
        }

        var properties = new AuthenticationProperties { RedirectUri = postLogoutRedirectUri };
        if (!string.IsNullOrEmpty(tokens.IdToken))
        {
            properties.SetParameter(IdTokenHintParameter, tokens.IdToken);
        }

        try
        {
            // Redirects to the end-session endpoint, which ends the SSO session and returns through
            // /signout-callback-oidc to RedirectUri.
            await httpContext.SignOutAsync(OidcScheme, properties);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception,
                "Signing out at the identity provider failed; the local session was removed, the identity provider session may remain.");
            return TypedResults.Redirect(postLogoutRedirectUri);
        }

        // Keep the identity provider's redirect; only redirect to the post-logout URL if the OIDC handler didn't set one.
        return string.IsNullOrEmpty(httpContext.Response.Headers.Location)
            ? TypedResults.Redirect(postLogoutRedirectUri)
            : TypedResults.Empty;
    }

    private static async Task RevokeRefreshTokenAsync(
        HttpContext httpContext, ITokenRevocationService tokenRevocation, string refreshToken, ILogger logger)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(httpContext.RequestAborted);
        timeout.CancelAfter(RevocationTimeout);

        try
        {
            if (!await tokenRevocation.RevokeRefreshTokenAsync(refreshToken, timeout.Token))
            {
                logger.LogWarning("The identity provider did not revoke the session's refresh token; logout continues.");
            }
        }
        catch (OperationCanceledException) when (!httpContext.RequestAborted.IsCancellationRequested)
        {
            logger.LogWarning("Revoking the session's refresh token timed out after {Timeout}; logout continues.", RevocationTimeout);
        }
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
