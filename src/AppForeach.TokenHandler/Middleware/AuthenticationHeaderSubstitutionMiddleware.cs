using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Http;

namespace AppForeach.TokenHandler.Middleware;

public class AuthenticationHeaderSubstitutionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ITokenStorageService _tokenStorageService;
    private readonly ITokenRefreshService _tokenRefreshService;

    const string AuthenticationHeaderName = "Authorization";

    public AuthenticationHeaderSubstitutionMiddleware(
        RequestDelegate next,
        ITokenStorageService tokenStorageService,
        ITokenRefreshService tokenRefreshService)
    {
        _next = next;
        _tokenStorageService = tokenStorageService;
        _tokenRefreshService = tokenRefreshService;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var sessionId = TokenHandlerSessionId.FromRequest(context.Request);

        if (sessionId is not null)
        {
            var tokenResponse = await _tokenStorageService.GetAsync(sessionId, context.RequestAborted);

            if (tokenResponse is not null)
            {
                // The Authorization header that may have carried the session id is replaced below; keep the id for
                // later code (logout, the session authentication scheme).
                context.Items[TokenHandlerSessionId.ItemKey] = sessionId;

                var now = DateTimeOffset.UtcNow;
                if (_tokenRefreshService.ShouldRefresh(tokenResponse, now))
                {
                    var refreshedToken = await _tokenRefreshService.RefreshAsync(tokenResponse, context.RequestAborted);
                    if (refreshedToken is not null)
                    {
                        await _tokenStorageService.StoreAsync(sessionId, refreshedToken, context.RequestAborted);
                        context.Request.Headers[AuthenticationHeaderName] = $"Bearer {refreshedToken.AccessToken}";
                    }
                }
                else
                {
                    context.Request.Headers[AuthenticationHeaderName] = $"Bearer {tokenResponse.AccessToken}";
                }
            }
        }

        await _next(context);
    }
}
