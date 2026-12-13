using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;

namespace AppForeach.TokenHandler.Extensions;

public class TokenHandlerOptions
{
    public string AuthenticationCookieName { get; set; } = "session-id";
    public CookieOptions CookieOptions { get; set; } = new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Lax
    };
    public OpenIdConnectOptions OidcOptions { get; set; } = new();
    public CacheOptions CacheOptions { get; set; } = new();
    public AccessTokenOptions AccessTokenOptions { get; set; } = new();
    public RefreshTokenOptions RefreshTokenOptions { get; set; } = new();

    internal void ValidateRequiredOptions()
    {
        var missingOptions = new List<string>();
        if (string.IsNullOrWhiteSpace(CacheOptions?.RedisConnectionString))
            missingOptions.Add("Redis:ConnectionString");

        if (string.IsNullOrWhiteSpace(OidcOptions?.Authority))
            missingOptions.Add($"OidcOptions.{nameof(OidcOptions.Authority)}");

        if (string.IsNullOrWhiteSpace(OidcOptions?.ClientId))
            missingOptions.Add($"OidcOptions.{nameof(OidcOptions.ClientId)}");

        if (string.IsNullOrWhiteSpace(OidcOptions?.ClientSecret))
            missingOptions.Add($"OidcOptions.{nameof(OidcOptions.ClientSecret)}");

        if (missingOptions.Count > 0)
            throw new InvalidOperationException($"Required configuration is missing: {string.Join(", ", missingOptions)}.");
    }
}
