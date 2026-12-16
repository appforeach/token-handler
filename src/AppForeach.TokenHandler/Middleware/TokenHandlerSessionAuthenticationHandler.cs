using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.Encodings.Web;
using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace AppForeach.TokenHandler.Middleware;

//TODO: revisit this class

/// <summary>
/// The <see cref="TokenHandlerSessionDefaults.AuthenticationScheme"/> scheme: the request is authenticated when its
/// configured opaque authentication cookie resolves to a ticket and token session. The principal carries the
/// session id and claims of the session's stored ID token, with the name and role claim types of the OIDC
/// scheme, so role and claim requirements work as they would against the user who logged in. The challenge is the
/// base class's 401.
/// </summary>
internal sealed class TokenHandlerSessionAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    ITokenStorageService tokenStorage,
    IOptionsMonitor<OpenIdConnectOptions> oidcOptions)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    private const string OidcScheme = "oidc";

    private static readonly JwtSecurityTokenHandler JwtReader = new();

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var cookieAuthentication = await Context.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        var sessionId = cookieAuthentication.GetSessionId();
        if (sessionId is null)
        {
            return AuthenticateResult.NoResult();
        }

        var tokens = await tokenStorage.GetAsync(sessionId, Context.RequestAborted);
        if (tokens is null)
        {
            return AuthenticateResult.NoResult();
        }

        var claims = new List<Claim> { new(TokenHandlerSessionDefaults.SessionIdClaimType, sessionId) };
        claims.AddRange(ReadIdTokenClaims(tokens.IdToken, sessionId));

        var validation = oidcOptions.Get(OidcScheme).TokenValidationParameters;
        var identity = new ClaimsIdentity(claims, Scheme.Name, validation.NameClaimType, validation.RoleClaimType);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    private IEnumerable<Claim> ReadIdTokenClaims(string? idToken, string sessionId)
    {
        if (string.IsNullOrEmpty(idToken))
        {
            return [];
        }

        try
        {
            // The ID token came from Keycloak's token endpoint (and was validated at login), so it is read, not validated
            // again; claim types stay as in the token (sub, preferred_username, roles, ...).
            return JwtReader.ReadJwtToken(idToken).Claims;
        }
        catch (Exception exception) when (exception is ArgumentException or SecurityTokenException)
        {
            Logger.LogWarning(exception, "The ID token stored for session {SessionId} can't be read; its claims are left out.", sessionId);
            return [];
        }
    }
}
