using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Options.Validators;

internal sealed class OidcOptionsValidator : IValidateOptions<TokenHandlerOptions>
{
    public ValidateOptionsResult Validate(string? name, TokenHandlerOptions options)
    {
        var oidcOptions = new OpenIdConnectOptions();
        options.ConfigureOidcOptions?.Invoke(oidcOptions);

        var missingOptions = new List<string>();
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
}
