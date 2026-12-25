using AppForeach.TokenHandler.Logging;
using AppForeach.TokenHandler.Authentication.Endpoints;
using AppForeach.TokenHandler.Configuration;
using AppForeach.TokenHandler.Sessions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Security.Claims;
using static AppForeach.TokenHandler.Sessions.Extensions.SessionExtensions;

namespace AppForeach.TokenHandler.Authentication;

/// <summary>Creates the token handler session before the cookie handler stores the authentication ticket.</summary>
internal sealed class TokenHandlerOpenIdConnectEvents(IOptions<TokenHandlerOptions> options, ITokenStorageService storage, ILogger<TokenHandlerOpenIdConnectEvents> logger) : OpenIdConnectEvents
{
    public override Task RedirectToIdentityProvider(RedirectContext context)
    {
        foreach (var name in options.Value.AllowedOidcParameters ?? [])
        {
            if (context.Properties.GetParameter<string>(name) is { } value
                && !string.IsNullOrWhiteSpace(value))
                context.ProtocolMessage.SetParameter(name, value);
        }

        return Task.CompletedTask;
    }

    public override Task RedirectToIdentityProviderForSignOut(RedirectContext context)
    {
        if (context.Properties?.GetParameter<string>(LogoutEndpoint.IdTokenHintParameter) is { Length: > 0 } idToken)
        {
            context.ProtocolMessage.IdTokenHint = idToken;
        }

        return Task.CompletedTask;
    }

    public override async Task RemoteFailure(RemoteFailureContext context)
    {
        if (context.Failure is not AuthenticationFailureException { Message: "Correlation failed." })
        {
            if (context.Failure is { } ex)
                logger.LogError(TokenHandlerEventIds.LoginFailed, ex, "Remote login failed.");
            return;
        }

        logger.LogError(TokenHandlerEventIds.LoginFailed, context.Failure, "Login failed because the correlation check failed.");

        context.HandleResponse();
        context.Response.Headers.CacheControl = "no-store";

        if (options.Value.LoginFailureRedirectUri is { } loginFailureRedirectUri)
        {
            context.Response.Redirect(loginFailureRedirectUri);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        context.Response.ContentType = "text/plain; charset=utf-8";
        await context.Response.WriteAsync("Your login attempt could not be completed. Return to the application and sign in again.", context.HttpContext.RequestAborted);
    }

    public override async Task TokenValidated(TokenValidatedContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.TokenEndpointResponse is null)
        {
            throw new InvalidOperationException("OIDC token validation did not provide a token endpoint response.");
        }

        var identity = context.Principal?.Identity as ClaimsIdentity
            ?? throw new InvalidOperationException("OIDC token validation did not provide a mutable claims identity.");
        try
        {
            var sessionId = await storage.StoreAsync(context.TokenEndpointResponse, context.HttpContext.RequestAborted);
            identity.AddClaim(new Claim(SessionIdClaimType, sessionId));
            var user = context.Principal;
            logger.LogInformation(TokenHandlerEventIds.SessionCreated,
                "Validated token and stored token with session ID: {SessionId} for {GivenName} {Surname} (sub: {Sub}).",
                sessionId, user.GetGivenName() ?? "unknown", user.GetSurname() ?? "unknown",
                user.GetUserSubject()?.Value ?? "unknown");
        }
        catch (SessionLockUnavailableException ex)
        {
            logger.LogError(TokenHandlerEventIds.LockFailed, ex, "Failed to lock the session.");
            context.HandleResponse();
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        }
    }
}
