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
    public async Task<IResult> LogoutAsync(HttpContext httpContext)
    {
        var options = tokenHandlerOptions.Value;
        var postLogoutRedirectUri = options.PostLogoutRedirectUri;
        var cookieName = options.CookieOptions.Name;
        var hasSessionCookie = !string.IsNullOrWhiteSpace(httpContext.Request.Cookies[cookieName]);
        var cookieAuthentication = await httpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        var sessionId = cookieAuthentication.GetSessionId();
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
            catch (SessionLockUnavailableException)
            {
                return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }
        if (hasSessionCookie)
        {
            httpContext.Response.Cookies.Delete(cookieName);
        }

        await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);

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

    private async Task RevokeRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RevocationTimeout);

        try
        {
            if (!await tokenService.RevokeRefreshTokenAsync(refreshToken, timeout.Token))
            {
                logger.LogWarning("The identity provider did not revoke the session's refresh token; logout continues.");
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Revoking the session's refresh token timed out after {Timeout}; logout continues.", RevocationTimeout);
        }
    }
}

