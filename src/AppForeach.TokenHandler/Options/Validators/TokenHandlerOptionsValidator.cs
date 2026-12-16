using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Options.Validators;

internal sealed class TokenHandlerOptionsValidator : IValidateOptions<TokenHandlerOptions>
{
    public ValidateOptionsResult Validate(string? name, TokenHandlerOptions options)
    {
        if (!IsValidPostLogoutRedirectUri(options.PostLogoutRedirectUri))
        {
            return ValidateOptionsResult.Fail(
                $"TokenHandlerOptions.{nameof(options.PostLogoutRedirectUri)} must be a local path ('/...') or an absolute http or https URL; got '{options.PostLogoutRedirectUri}'.");
        }

        var missingOptions = new List<string>();
        if (string.IsNullOrWhiteSpace(options.CacheOptions?.RedisConnectionString))
            missingOptions.Add("Redis:ConnectionString");

        var oidcOptions = new OpenIdConnectOptions();
        options.ConfigureOidcOptions?.Invoke(oidcOptions);

        if (string.IsNullOrWhiteSpace(oidcOptions.Authority))
            missingOptions.Add($"ConfigureOidcOptions.{nameof(oidcOptions.Authority)}");

        if (string.IsNullOrWhiteSpace(oidcOptions.ClientId))
            missingOptions.Add($"ConfigureOidcOptions.{nameof(oidcOptions.ClientId)}");

        if (string.IsNullOrWhiteSpace(oidcOptions.ClientSecret))
            missingOptions.Add($"ConfigureOidcOptions.{nameof(oidcOptions.ClientSecret)}");

        return missingOptions.Count > 0
            ? ValidateOptionsResult.Fail($"Required configuration is missing: {string.Join(", ", missingOptions)}.")
            : ValidateOptionsResult.Success;
    }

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
