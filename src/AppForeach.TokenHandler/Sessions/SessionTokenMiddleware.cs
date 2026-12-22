using AppForeach.TokenHandler.Sessions.Extensions;
using AppForeach.TokenHandler.Tokens;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;

namespace AppForeach.TokenHandler.Sessions;

public class SessionTokenMiddleware(RequestDelegate next, ITokenService tokenService)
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
        if (sessionId is null)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var accessToken = await tokenService.GetAccessToken(sessionId, context.RequestAborted);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        context.SetBearerToken(accessToken);
        await next(context);
    }
}
