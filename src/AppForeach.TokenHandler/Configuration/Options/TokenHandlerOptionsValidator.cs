using AppForeach.TokenHandler.Authentication.Options;
using AppForeach.TokenHandler.Caching.Options;
using AppForeach.TokenHandler.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Configuration.Options;

/// <summary>Adapts validation of token handler settings to the options types they contain.</summary>
internal sealed class TokenHandlerOptionsValidator(
    CacheOptionsValidator cacheOptionsValidator,
    OidcOptionsValidator oidcOptionsValidator,
    RedirectUriValidator redirectUriValidator,
    EndpointOptionsValidator endpointOptionsValidator)
    : IValidateOptions<TokenHandlerOptions>
{
    private static readonly HashSet<string> ReservedOidcParameterNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "returnUrl", "client_id", "client_secret", "client_assertion", "client_assertion_type",
        "redirect_uri", "response_type", "response_mode", "scope", "state", "nonce",
        "code_challenge", "code_challenge_method", "code_verifier", "request", "request_uri",
        "grant_type", "code", "refresh_token", "access_token", "id_token", "id_token_hint",
        "post_logout_redirect_uri"
    };

    private static bool IsAllowedOidcParameterName(string? name) =>
        !string.IsNullOrEmpty(name)
        && name.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.')
        && !ReservedOidcParameterNames.Contains(name);

    public ValidateOptionsResult Validate(string? name, TokenHandlerOptions options)
    {
        var failures = new List<string>();
        if (options.RefreshTokenOptions.AbsoluteExpirationInMinutes < TimeSpan.Zero)
            failures.Add("RefreshTokenOptions.AbsoluteExpirationInMinutes must be zero or greater.");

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

        for (var index = 0; index < options.AllowedRedirectUrls?.Count; index++)
        {
            if (!LoginRedirectPolicy.IsValidPrefix(options.AllowedRedirectUrls[index]))
                failures.Add($"TokenHandlerOptions.AllowedRedirectUrls[{index}] must be an absolute HTTP(S) prefix without credentials, query, fragment, wildcard or ambiguous path syntax.");
        }

        var parameterNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < options.AllowedOidcParameters?.Count; index++)
        {
            var parameterName = options.AllowedOidcParameters[index];
            if (!IsAllowedOidcParameterName(parameterName) || !parameterNames.Add(parameterName))
                failures.Add($"TokenHandlerOptions.AllowedOidcParameters[{index}] must be a unique, valid and non-reserved OIDC parameter name.");
        }

        var endpointOptionsResult = endpointOptionsValidator.Validate(name, options.EndpointOptions);
        if (endpointOptionsResult.Failed)
            failures.AddRange(endpointOptionsResult.Failures);

        return failures.Count > 0
            ? ValidateOptionsResult.Fail(failures)
            : ValidateOptionsResult.Success;
    }
}
