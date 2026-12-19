using Microsoft.AspNetCore.Authentication.OpenIdConnect;

namespace AppForeach.TokenHandler.Options;

//TODO: OIDC Options acr_values, etc are still needed for login bypass
public class TokenHandlerOptions
{
    // TODO: Validate redirect URLs against this gateway allowlist in loginService
    public List<string> AllowedRedirectUrls { get; set; } = [];
    public CookieOptions CookieOptions { get; set; } = new();
    public Action<OpenIdConnectOptions>? ConfigureOidcOptions { get; set; }
    public CacheOptions CacheOptions { get; set; } = new();
    public AccessTokenOptions AccessTokenOptions { get; set; } = new();
    public BackgroundRefreshOptions BackgroundRefreshOptions { get; set; } = new();
    public RefreshTokenOptions RefreshTokenOptions { get; set; } = new();

    /// <summary>Routes of the token handler endpoints that <c>UseTokenHandler</c> maps.</summary>
    public EndpointOptions EndpointOptions { get; set; } = new();

    /// <summary>
    /// Where the browser ends up after logout: a local path (<c>/...</c>) or an absolute <c>http</c>/<c>https</c> URL,
    /// e.g. the SPA's origin. Default <c>/</c>. Logout never takes the destination from the request, so an absolute
    /// URL here is not an open redirect.
    /// </summary>
    public string PostLogoutRedirectUri { get; set; } = "/";

    /// <summary>
    /// Where the browser is redirected after an OIDC correlation failure. Use a local path or an absolute
    /// HTTP(S) URL to an anonymously accessible page that lets the user retry login. If null, the callback
    /// returns HTTP 400 with a message explaining how to retry.
    /// </summary>
    public string? LoginFailureRedirectUri { get; set; }
}
