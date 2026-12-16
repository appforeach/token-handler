using AppForeach.TokenHandler.Extensions;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Claims;
using AppForeach.TokenHandler.Endpoints;

using static AppForeach.TokenHandler.Extensions.SessionExtensions;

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

        var identity = context.Principal?.Identity as ClaimsIdentity
            ?? throw new InvalidOperationException("OIDC token validation did not provide a mutable claims identity.");
        var storage = context.HttpContext.RequestServices.GetRequiredService<ITokenStorageService>();
        var sessionId = await storage.StoreAsync(context.TokenEndpointResponse, context.HttpContext.RequestAborted);
        identity.AddClaim(new Claim(SessionIdClaimType, sessionId));
    }
}
