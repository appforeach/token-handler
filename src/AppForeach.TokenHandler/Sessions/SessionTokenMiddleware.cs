using AppForeach.TokenHandler.Logging;
using Microsoft.Extensions.Logging;
using AppForeach.TokenHandler.Sessions.Extensions;
using AppForeach.TokenHandler.Tokens;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;

namespace AppForeach.TokenHandler.Sessions;

public class SessionTokenMiddleware(RequestDelegate next, ITokenService tokenService, Microsoft.Extensions.Logging.ILogger<SessionTokenMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null)
        {
            await next(context);
            return;
        }

        var authentication = await context.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        var sessionId = authentication.GetSessionId();
        var user = authentication.Principal ?? context.User;
        if (sessionId is null)
        {
            logger.LogInformation(TokenHandlerEventIds.RequestUnauthorized, "Unauthorized request for {Name} {Surname} (sub: {Sub}).", user.GetGivenName() ?? "unknown", user.GetSurname() ?? "unknown", user.GetUserSubject()?.Value ?? "unknown");
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var accessToken = await tokenService.GetAccessToken(sessionId, context.RequestAborted);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            logger.LogInformation(TokenHandlerEventIds.RequestUnauthorized, "Unauthorized request for {Name} {Surname} (sub: {Sub}).", user.GetGivenName() ?? "unknown", user.GetSurname() ?? "unknown", user.GetUserSubject()?.Value ?? "unknown");
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        context.SetBearerToken(accessToken);
        await next(context);
    }
}
