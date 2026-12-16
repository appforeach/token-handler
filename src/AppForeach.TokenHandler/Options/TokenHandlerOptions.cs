using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;

namespace AppForeach.TokenHandler.Options;

//TODO: OIDC Options acr_values, etc are still needed for login bypass
public class TokenHandlerOptions
{
    public string AuthenticationCookieName { get; set; } = "session-id";
    // TODO: Validate redirect URLs against this gateway allowlist in loginService
    public List<string> AllowedRedirectUrls { get; set; } = [];

    public CookieAuthenticationOptions CookieOptions { get; set; } = new()
    {
        Cookie = 
        {
            SecurePolicy = CookieSecurePolicy.Always,
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Path = "/",
        }
    };
    public Action<OpenIdConnectOptions>? ConfigureOidcOptions { get; set; }
    public CacheOptions CacheOptions { get; set; } = new();
    public AccessTokenOptions AccessTokenOptions { get; set; } = new();
    public RefreshTokenOptions RefreshTokenOptions { get; set; } = new();

    /// <summary>Routes of the token handler endpoints that <c>UseTokenHandler</c> maps.</summary>
    public EndpointOptions EndpointOptions { get; set; } = new();

    /// <summary>
    /// Where the browser ends up after logout: a local path (<c>/...</c>) or an absolute <c>http</c>/<c>https</c> URL,
    /// e.g. the SPA's origin. Default <c>/</c>. Logout never takes the destination from the request, so an absolute
    /// URL here is not an open redirect.
    /// </summary>
    public string PostLogoutRedirectUri { get; set; } = "/";
}
