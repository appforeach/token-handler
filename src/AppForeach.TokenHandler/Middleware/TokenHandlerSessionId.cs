using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;

namespace AppForeach.TokenHandler.Middleware;

/// <summary>
/// Finds the token handler session id of a request, the same way everywhere (middleware, logout, the session
/// authentication scheme).
/// </summary>
internal static class TokenHandlerSessionId
{
    /// <summary>
    /// <see cref="HttpContext.Items"/> key under which <see cref="AuthenticationHeaderSubstitutionMiddleware"/> keeps the
    /// session id it resolved, because it replaces the <c>Authorization</c> header that may have carried it.
    /// </summary>
    public const string ItemKey = "AppForeach.TokenHandler.SessionId";

    /// <summary>
    /// The session id sent with the request: the value of an <c>Authorization: Bearer &lt;value&gt;</c> header if there
    /// is one (it wins over the cookie), otherwise the session cookie. Null when neither carries a value.
    /// </summary>
    public static string? GetSessionId(this HttpRequest request, string authenticationCookieName)
    {
        var authorization = request.Headers.Authorization.ToString();
        var bearerPrefix = $"{JwtBearerDefaults.AuthenticationScheme} ";
        if (authorization.StartsWith(bearerPrefix, StringComparison.Ordinal))
        {
            var value = authorization[bearerPrefix.Length..].Trim();
            return value.Length == 0 ? null : value;
        }

        var cookie = request.Cookies[authenticationCookieName];
        return string.IsNullOrWhiteSpace(cookie) ? null : cookie;
    }

    /// <summary>
    /// The session id the middleware already resolved for this request, or, if it hasn't run (or found no session),
    /// the one sent with the request.
    /// </summary>
    public static string? Resolve(HttpContext context, string authenticationCookieName) =>
        context.Items[ItemKey] as string ?? context.Request.GetSessionId(authenticationCookieName);
}
