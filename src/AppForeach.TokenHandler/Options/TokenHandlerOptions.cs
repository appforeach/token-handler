using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;

namespace AppForeach.TokenHandler.Options;

//TODO: OIDC Options acr_values, etc are still needed for login bypass
public class TokenHandlerOptions
{
    public string AuthenticationCookieName { get; set; } = "session-id";
    // TODO: Validate redirect URLs against this gateway allowlist.
    public List<string> AllowedRedirectUrls { get; set; } = [];

    //TODO: Expiration settings are needed
    public CookieOptions CookieOptions { get; set; } = new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Lax
    };
    public Action<OpenIdConnectOptions>? ConfigureOidcOptions { get; set; }
    public CacheOptions CacheOptions { get; set; } = new();
    public AccessTokenOptions AccessTokenOptions { get; set; } = new();
    public RefreshTokenOptions RefreshTokenOptions { get; set; } = new();

    /// <summary>Routes of the token handler endpoints that <c>UseTokenHandler</c> maps.</summary>
    public TokenHandlerEndpointOptions EndpointOptions { get; set; } = new();

    internal void ValidateRequiredOptions()
    {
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
}
