using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using AppForeach.TokenHandler.Extensions;

namespace AppForeach.TokenHandler.Middleware;

public class AuthenticationHeaderSubstitutionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ITokenService _tokenService;
    private readonly TokenHandlerOptions _tokenHandlerOptions;

    public AuthenticationHeaderSubstitutionMiddleware(
        RequestDelegate next,
        ITokenService tokenService,
        IOptions<TokenHandlerOptions> tokenHandlerOptions)
    {
        _next = next;
        _tokenService = tokenService;
        _tokenHandlerOptions = tokenHandlerOptions.Value;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var sessionId = context.Request.GetSessionId(_tokenHandlerOptions.AuthenticationCookieName);

        if (sessionId is not null)
        {
            var accessToken = await _tokenService.GetAccessToken(sessionId, context.RequestAborted);

            if (accessToken is not null)
            {
                // The Authorization header that may have carried the session id is replaced below; keep the id for
                // later code (logout, the session authentication scheme).
                context.Items[TokenHandlerSessionId.ItemKey] = sessionId;
                context.SetBearerToken(accessToken);
            }
        }

        await _next(context);
    }
}
