using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Security.Claims;
using static AppForeach.TokenHandler.Extensions.SessionExtensions;

namespace AppForeach.TokenHandler.Services;

/// <summary>Creates the token handler session before the cookie handler stores the authentication ticket.</summary>
internal sealed class TokenHandlerOpenIdConnectEvents : OpenIdConnectEvents
{
    internal TokenHandlerOpenIdConnectEvents(string? loginFailureRedirectUri)
    {
        OnTokenValidated = HandleTokenValidatedAsync;
        OnRemoteFailure = context => HandleRemoteFailureAsync(context, loginFailureRedirectUri);
        OnRedirectToIdentityProviderForSignOut = context =>
        {
            if (context.Properties?.GetParameter<string>(LogoutService.IdTokenHintParameter) is { Length: > 0 } idToken)
            {
                context.ProtocolMessage.IdTokenHint = idToken;
            }

            return Task.CompletedTask;
        };
    }

    private static async Task HandleRemoteFailureAsync(RemoteFailureContext context, string? loginFailureRedirectUri)
    {
        if (context.Failure is not AuthenticationFailureException { Message: "Correlation failed." })
            return;

        var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<TokenHandlerOpenIdConnectEvents>>();
        logger.LogWarning("OIDC login failed correlation validation. The user must start a new login attempt.");

        context.HandleResponse();
        context.Response.Headers.CacheControl = "no-store";

        if (loginFailureRedirectUri is not null)
        {
            context.Response.Redirect(loginFailureRedirectUri);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        context.Response.ContentType = "text/plain; charset=utf-8";
        await context.Response.WriteAsync("Your login attempt could not be completed. Return to the application and sign in again.", context.HttpContext.RequestAborted);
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
