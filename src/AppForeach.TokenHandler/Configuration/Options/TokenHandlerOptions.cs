using AppForeach.TokenHandler.Authentication.Options;
using AppForeach.TokenHandler.Caching.Options;
using AppForeach.TokenHandler.Tokens.Options;
using AppForeach.TokenHandler.Tokens.Refresh.Options;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;

namespace AppForeach.TokenHandler.Configuration.Options;

public class TokenHandlerOptions
{
    /// <summary>Absolute HTTP(S) prefixes allowed as login return URLs. Local paths are always allowed.</summary>
    public List<string> AllowedRedirectUrls { get; set; } = [];
    /// <summary>OIDC authorization parameter names callers may supply on individual login requests.</summary>
    public List<string> AllowedOidcParameters { get; set; } = [];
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
