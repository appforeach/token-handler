using AppForeach.TokenHandler.Options;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Extensions;

public static class TokenValidatedContextExtensions
{
    public static void SetCookie(this TokenValidatedContext context, string sessionId)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        var tokenHandlerOptions = context.HttpContext.RequestServices.GetRequiredService<IOptions<TokenHandlerOptions>>().Value;

        context.HttpContext.Response.Cookies.Append(tokenHandlerOptions.AuthenticationCookieName, sessionId, tokenHandlerOptions.CookieOptions);
    }
}
