using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Options.Validators;

/// <summary>Adapts validation of token handler settings to the options types they contain.</summary>
internal sealed class TokenHandlerOptionsValidator(
    CacheOptionsValidator cacheOptionsValidator,
    OidcOptionsValidator oidcOptionsValidator,
    RedirectUriValidator redirectUriValidator,
    EndpointOptionsValidator endpointOptionsValidator)
    : IValidateOptions<TokenHandlerOptions>
{
    public ValidateOptionsResult Validate(string? name, TokenHandlerOptions options)
    {
        var failures = new List<string>();

        var cacheResult = cacheOptionsValidator.Validate(name, options.CacheOptions);
        if (cacheResult.Failed)
            failures.AddRange(cacheResult.Failures);

        var oidcOptions = new OpenIdConnectOptions();
        options.ConfigureOidcOptions?.Invoke(oidcOptions);
        var oidcResult = oidcOptionsValidator.Validate(TokenHandlerDefaults.OidcScheme, oidcOptions);
        if (oidcResult.Failed)
            failures.AddRange(oidcResult.Failures);

        var redirectUriResult = redirectUriValidator.Validate(options.PostLogoutRedirectUri, nameof(TokenHandlerOptions.PostLogoutRedirectUri));
        if (redirectUriResult.Failed)
            failures.AddRange(redirectUriResult.Failures);

        if (options.LoginFailureRedirectUri is not null)
        {
            var loginFailureRedirectResult = redirectUriValidator.Validate(options.LoginFailureRedirectUri, nameof(TokenHandlerOptions.LoginFailureRedirectUri));
            if (loginFailureRedirectResult.Failed)
                failures.AddRange(loginFailureRedirectResult.Failures);
        }

        var endpointOptionsResult = endpointOptionsValidator.Validate(name, options.EndpointOptions);
        if (endpointOptionsResult.Failed)
            failures.AddRange(endpointOptionsResult.Failures);

        return failures.Count > 0
            ? ValidateOptionsResult.Fail(failures)
            : ValidateOptionsResult.Success;
    }
}
