using System.Security.Claims;
using System.Text.Encodings.Web;
using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Middleware;

/// <summary>
/// The <see cref="TokenHandlerSessionDefaults.AuthenticationScheme"/> scheme: the request is authenticated when its
/// session id (see <see cref="TokenHandlerSessionId"/>) names a session in token storage. The challenge is the base
/// class's 401.
/// </summary>
internal sealed class TokenHandlerSessionAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    ITokenStorageService tokenStorage)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var sessionId = TokenHandlerSessionId.Resolve(Context);
        if (sessionId is null)
        {
            return AuthenticateResult.NoResult();
        }

        var tokens = await tokenStorage.GetAsync(sessionId, Context.RequestAborted);
        if (tokens is null)
        {
            return AuthenticateResult.NoResult();
        }

        var identity = new ClaimsIdentity([new Claim(TokenHandlerSessionDefaults.SessionIdClaimType, sessionId)], Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }
}
