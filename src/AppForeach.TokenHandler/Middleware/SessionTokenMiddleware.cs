using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Middleware;

public class SessionTokenMiddleware(RequestDelegate next, ITokenService tokenService, IOptions<TokenHandlerOptions> tokenHandlerOptions)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null)
        {
            await next(context);
            return;
        }

        var sessionId = context.Request.GetSessionId(tokenHandlerOptions.Value.AuthenticationCookieName);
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
