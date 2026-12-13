using Microsoft.AspNetCore.Authentication.OpenIdConnect;

namespace AppForeach.TokenHandler.Extensions;

public class TokenHandlerOptions
{
    public OpenIdConnectOptions OidcOptions { get; set; } = new();
    public TimeSpan RefreshBeforeExpirationInMinutes { get; set; } = TimeSpan.FromMinutes(5);
    public string RedisConnectionString { get; set; } = string.Empty;

    internal void ValidateRequiredOptions()
    {
        var missingOptions = new List<string>();
        if (string.IsNullOrWhiteSpace(RedisConnectionString))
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
