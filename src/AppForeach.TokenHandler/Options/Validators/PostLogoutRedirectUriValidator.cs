using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Options.Validators;

internal sealed class PostLogoutRedirectUriValidator
{
    public ValidateOptionsResult Validate(string? uri)
    {
        return IsValidPostLogoutRedirectUri(uri)
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(
                $"TokenHandlerOptions.{nameof(TokenHandlerOptions.PostLogoutRedirectUri)} must be a local path ('/...') or an absolute http or https URL; got '{uri}'.");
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
