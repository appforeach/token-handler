using Microsoft.AspNetCore.Authentication.OpenIdConnect;

namespace AppForeach.TokenHandler.Extensions;

public class TokenHandlerOptions
{
    public OpenIdConnectOptions OidcOptions { get; set; } = new();
    public TimeSpan RefreshBeforeExpirationInMinutes { get; set; } = TimeSpan.FromMinutes(5);
    public string RedisConnectionString { get; set; } = "localhost:6379";

    public static TokenHandlerOptions Default => new TokenHandlerOptions
    {
        RefreshBeforeExpirationInMinutes = TimeSpan.FromMinutes(5),
        RedisConnectionString = "localhost:6379"
    };

    internal void ValidateRequiredOidcOptions()
    {
        ArgumentNullException.ThrowIfNull(OidcOptions);

        var missingOptions = new List<string>();
        if (string.IsNullOrWhiteSpace(OidcOptions.Authority))
        {
            missingOptions.Add(nameof(OidcOptions.Authority));
        }

        if (string.IsNullOrWhiteSpace(OidcOptions.ClientId))
        {
            missingOptions.Add(nameof(OidcOptions.ClientId));
        }

        if (string.IsNullOrWhiteSpace(OidcOptions.ClientSecret))
        {
            missingOptions.Add(nameof(OidcOptions.ClientSecret));
        }

        if (missingOptions.Count > 0)
        {
            throw new InvalidOperationException(
                $"Required OIDC options are missing: {string.Join(", ", missingOptions.Select(name => $"OidcOptions.{name}"))}.");
        }
    }
}
