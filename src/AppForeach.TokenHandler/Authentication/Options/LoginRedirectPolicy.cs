using System.Diagnostics.CodeAnalysis;

namespace AppForeach.TokenHandler.Authentication.Options;

internal static class LoginRedirectPolicy
{
    internal static bool IsValidPrefix(string? value) =>
        TryParseAbsolute(value, out _) && value!.IndexOfAny(['?', '#', '*']) < 0;

    internal static bool IsAllowed(string? value, List<string>? prefixes)
    {
        if (!HasSafeSyntax(value))
            return false;

        if (IsLocalUrl(value))
            return HasSafePath(value.Split('?', '#')[0]);

        if (!TryParseAbsolute(value, out var destination))
            return false;

        foreach (var prefix in prefixes ?? [])
        {
            if (!IsValidPrefix(prefix) || !TryParseAbsolute(prefix, out var allowed))
                continue;

            var path = allowed.AbsolutePath.TrimEnd('/');
            if (destination.Scheme == allowed.Scheme
                && string.Equals(destination.IdnHost, allowed.IdnHost, StringComparison.OrdinalIgnoreCase)
                && destination.Port == allowed.Port
                && (destination.AbsolutePath == path
                    || destination.AbsolutePath.StartsWith(path + "/", StringComparison.Ordinal)))
                return true;
        }

        return false;
    }

    /// <summary>A path on this site (<c>/...</c>), not a protocol-relative (<c>//host</c>, <c>/\host</c>) or absolute URL.</summary>
    private static bool IsLocalUrl(string url)
    {
        if (!url.StartsWith('/'))
        {
            return false;
        }

        if (url.Length == 1)
        {
            return true;
        }

        return url[1] != '/' && url[1] != '\\' && !url.Any(char.IsControl);
    }

    private static bool TryParseAbsolute(string? value, out Uri uri)
    {
        uri = null!;
        if (!HasSafeSyntax(value))
            return false;

        var schemeEnd = value.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0)
            return false;

        var remainder = value[(schemeEnd + 3)..];
        var authorityEnd = remainder.IndexOfAny(['/', '?', '#']);
        var authority = authorityEnd < 0 ? remainder : remainder[..authorityEnd];
        if (authority.Length == 0 || authority.Any(char.IsWhiteSpace)
            || authority.IndexOfAny(['@', '%', '*']) >= 0)
            return false;

        var path = authorityEnd < 0 ? "" : remainder[authorityEnd..].Split('?', '#')[0];
        if (!HasSafePath(path)
            || !Uri.TryCreate(value, UriKind.Absolute, out var parsed)
            || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
            || parsed.HostNameType == UriHostNameType.Unknown
            || parsed.UserInfo.Length != 0)
            return false;

        uri = parsed;
        return true;
    }

    private static bool HasSafeSyntax([NotNullWhen(true)] string? value)
    {
        if (string.IsNullOrEmpty(value) || value != value.Trim()
            || value.Contains('\\') || value.Any(char.IsControl))
            return false;

        for (var index = 0; index < value.Length; index++)
        {
            if (value[index] != '%')
                continue;

            if (index + 2 >= value.Length || !Uri.IsHexDigit(value[index + 1])
                || !Uri.IsHexDigit(value[index + 2]))
                return false;

            index += 2;
        }

        return true;
    }

    private static bool HasSafePath(string path)
    {
        foreach (var segment in path.Split('/'))
        {
            var decoded = Uri.UnescapeDataString(segment);
            if (decoded is "." or ".." || decoded.IndexOfAny(['/', '\\', '%']) >= 0
                || decoded.Any(char.IsControl))
                return false;
        }

        return true;
    }
}
