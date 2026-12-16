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
    public TokenHandlerEndpointOptions EndpointOptions { get; set; } = new();

    /// <summary>
    /// Where the browser ends up after logout: a local path (<c>/...</c>) or an absolute <c>http</c>/<c>https</c> URL,
    /// e.g. the SPA's origin. Default <c>/</c>. Logout never takes the destination from the request, so an absolute
    /// URL here is not an open redirect.
    /// </summary>
    public string PostLogoutRedirectUri { get; set; } = "/";

    //TODO: ValidateRequiredOptions rewrite to validatiors
    internal void ValidateRequiredOptions()
    {
        if (!IsValidPostLogoutRedirectUri(PostLogoutRedirectUri))
            throw new InvalidOperationException(
                $"TokenHandlerOptions.{nameof(PostLogoutRedirectUri)} must be a local path ('/...') or an absolute http or https URL; got '{PostLogoutRedirectUri}'.");

        var missingOptions = new List<string>();
        if (string.IsNullOrWhiteSpace(CacheOptions?.RedisConnectionString))
            missingOptions.Add("Redis:ConnectionString");

        var oidcOptions = new OpenIdConnectOptions();
        ConfigureOidcOptions?.Invoke(oidcOptions);

        if (string.IsNullOrWhiteSpace(oidcOptions.Authority))
            missingOptions.Add($"ConfigureOidcOptions.{nameof(oidcOptions.Authority)}");

        if (string.IsNullOrWhiteSpace(oidcOptions.ClientId))
            missingOptions.Add($"ConfigureOidcOptions.{nameof(oidcOptions.ClientId)}");

        if (string.IsNullOrWhiteSpace(oidcOptions.ClientSecret))
            missingOptions.Add($"ConfigureOidcOptions.{nameof(oidcOptions.ClientSecret)}");

        if (missingOptions.Count > 0)
            throw new InvalidOperationException($"Required configuration is missing: {string.Join(", ", missingOptions)}.");
    }

    //TODO: Move to logout service
    private static bool IsValidPostLogoutRedirectUri(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri) || uri.Any(char.IsControl))
            return false;

        // A local path, but not a protocol-relative one (//host or /\host).
        if (uri[0] == '/')
            return uri.Length == 1 || (uri[1] != '/' && uri[1] != '\\');

        return Uri.TryCreate(uri, UriKind.Absolute, out var absolute)
            && (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps);
    }
}
