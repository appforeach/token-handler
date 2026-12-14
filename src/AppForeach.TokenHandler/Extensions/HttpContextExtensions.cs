using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;

namespace AppForeach.TokenHandler.Extensions;

public static class HttpContextExtensions
{
    internal static string? GetSessionId(this HttpRequest request, string authenticationCookieName)
    {
        ArgumentNullException.ThrowIfNull(request);

        var cookie = request.Cookies[authenticationCookieName];
        return string.IsNullOrWhiteSpace(cookie) ? null : cookie;
    }

    public static void SetBearerToken(this HttpContext context, string accessToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(accessToken);

        context.Request.Headers.Authorization = new AuthenticationHeaderValue(JwtBearerDefaults.AuthenticationScheme, accessToken).ToString();
    }
}
