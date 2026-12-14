using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Claims;
using AppForeach.TokenHandler.Endpoints;

namespace AppForeach.TokenHandler.Services;

/// <summary>Creates the token handler session before the cookie handler stores the authentication ticket.</summary>
public sealed class TokenHandlerOpenIdConnectEvents : OpenIdConnectEvents
{
    public TokenHandlerOpenIdConnectEvents()
    {
        OnTokenValidated = HandleTokenValidatedAsync;
        OnRedirectToIdentityProviderForSignOut = context =>
        {
            if (context.Properties?.GetParameter<string>(TokenHandlerEndpoints.IdTokenHintParameter) is { Length: > 0 } idToken)
            {
                context.ProtocolMessage.IdTokenHint = idToken;
            }

            return Task.CompletedTask;
        };
    }

    private static async Task HandleTokenValidatedAsync(TokenValidatedContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.TokenEndpointResponse is null)
        {
            throw new InvalidOperationException("OIDC token validation did not provide a token endpoint response.");
        }

        var tokenService = context.HttpContext.RequestServices.GetRequiredService<ITokenService>();
        var sessionId = await tokenService.CreateSession(context.TokenEndpointResponse, context.HttpContext.RequestAborted);
        var identity = context.Principal?.Identity as ClaimsIdentity
            ?? throw new InvalidOperationException("OIDC token validation did not provide a mutable claims identity.");
        identity.AddClaim(new Claim(SessionStore.SessionIdClaimType, sessionId));
    }
}
