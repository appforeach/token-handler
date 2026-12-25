using AppForeach.TokenHandler.Logging;
using AppForeach.TokenHandler.Configuration;
using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Sessions.Extensions;
using AppForeach.TokenHandler.Tokens;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace AppForeach.TokenHandler.Authentication.Endpoints;

/// <summary>Ends the current token handler session.</summary>
public interface ILogoutEndpoint
{
    Task<IResult> LogoutAsync(HttpContext httpContext);
}

public class LogoutEndpoint(
    ITokenStorageService tokenStorage,
    ISessionService sessionService,
    ITokenService tokenService,
    ILogger<LogoutEndpoint> logger,
    IOptions<TokenHandlerOptions> tokenHandlerOptions,
    ISessionLockService sessionLocks) : ILogoutEndpoint
{
    /// <summary>
    /// Key of the <see cref="AuthenticationProperties.Parameters"/> entry through which logout hands the session's stored ID token
    /// to the OIDC sign-out, which sends it as <c>id_token_hint</c>.
    /// </summary>
    internal const string IdTokenHintParameter = "TokenHandler.IdTokenHint";

    /// <summary>How long logout waits for the identity provider to revoke the refresh token.</summary>
    internal static readonly TimeSpan RevocationTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Ends the session named by the configured cookie, in this order:
    /// <list type="number">
    /// <item>reads the session's tokens and revokes its refresh token at the identity provider (best effort: a failure
    /// or a timeout is logged as an error);</item>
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
    public async Task<IResult> LogoutAsync(HttpContext httpContext)
    {
        var options = tokenHandlerOptions.Value;
        var postLogoutRedirectUri = options.PostLogoutRedirectUri;
        var cookieName = options.CookieOptions.Name;
        var hasSessionCookie = !string.IsNullOrWhiteSpace(httpContext.Request.Cookies[cookieName]);
        var cookieAuthentication = await httpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        var sessionId = cookieAuthentication.GetSessionId();
        var user = cookieAuthentication.Principal;
        var givenName = user.GetGivenName() ?? "unknown";
        var surname = user.GetSurname() ?? "unknown";
        var subject = user.GetUserSubject()?.Value ?? "unknown";
        OpenIdConnectMessage? tokens = null;
        if (sessionId is not null)
        {
            try
            {
                await using var sessionLock = await sessionLocks.AcquireLockAsync(sessionId, httpContext.RequestAborted);
                var lockToken = sessionLock.CancellationToken;
                tokens = await tokenStorage.GetAsync(sessionId, lockToken);
                if (!string.IsNullOrWhiteSpace(tokens?.RefreshToken))
                    await RevokeRefreshTokenAsync(tokens.RefreshToken, lockToken);

                await sessionService.RemoveAsync(sessionId, lockToken);
                lockToken.ThrowIfCancellationRequested();
            }
            catch (SessionLockUnavailableException ex)
            {
                logger.LogError(TokenHandlerEventIds.LockFailed, ex, "Failed to lock the session during logout.");
                return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }
        if (hasSessionCookie)
        {
            httpContext.Response.Cookies.Delete(cookieName);
        }

        await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);

        if (sessionId is not null || hasSessionCookie)
            logger.LogInformation(TokenHandlerEventIds.LogoutCompleted, "Logged out user {GivenName} {Surname} (sub: {Sub}).", givenName, surname, subject);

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
            await httpContext.SignOutAsync(TokenHandlerDefaults.OidcScheme, properties);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(TokenHandlerEventIds.SignOutFailed, ex, "Failed to sign out user {GivenName} {Surname} (sub: {Sub}) at the identity provider.", givenName, surname, subject);
            return TypedResults.Redirect(postLogoutRedirectUri);
        }

        // Keep the identity provider's redirect; only redirect to the post-logout URL if the OIDC handler didn't set one.
        return string.IsNullOrEmpty(httpContext.Response.Headers.Location)
            ? TypedResults.Redirect(postLogoutRedirectUri)
            : TypedResults.Empty;
    }

    private async Task RevokeRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RevocationTimeout);

        try
        {
            await tokenService.RevokeRefreshTokenAsync(refreshToken, timeout.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(TokenHandlerEventIds.RevocationFailed, ex, "Refresh token revocation timed out.");
        }
    }
}

