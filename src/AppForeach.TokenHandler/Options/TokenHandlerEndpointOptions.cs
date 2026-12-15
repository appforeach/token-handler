namespace AppForeach.TokenHandler.Options;

/// <summary>
/// Routes of the token handler endpoints. Set them through <see cref="TokenHandlerOptions.EndpointOptions"/> in
/// <c>AddTokenHandler</c>; <c>UseTokenHandler</c> reads them once to map the endpoints, so later changes are ignored.
/// The paths are relative to <see cref="RoutePrefix"/>.
/// </summary>
public sealed class TokenHandlerEndpointOptions
{
    /// <summary>Prefix shared by all token handler endpoints. Default <c>/TokenHandler</c>.</summary>
    public string RoutePrefix { get; set; } = "/TokenHandler";

    /// <summary>Starts the OIDC login (challenge on the <c>oidc</c> scheme). Default <c>authorize</c>.</summary>
    public string AuthorizePath { get; set; } = "authorize";

    /// <summary>Removes the session and signs out. Default <c>logout</c>.</summary>
    public string LogoutPath { get; set; } = "logout";

    /// <summary>User information (placeholder). Default <c>userinfo</c>.</summary>
    public string UserInfoPath { get; set; } = "userinfo";

    /// <exception cref="InvalidOperationException">
    /// The prefix is null, a path is empty, or two paths are the same.
    /// </exception>
    internal void Validate()
    {
        const string settingPrefix = $"{nameof(TokenHandlerOptions)}.{nameof(TokenHandlerOptions.EndpointOptions)}";

        if (RoutePrefix is null)
        {
            throw new InvalidOperationException($"{settingPrefix}.{nameof(RoutePrefix)} must not be null.");
        }

        (string Name, string Path)[] paths =
        [
            (nameof(AuthorizePath), AuthorizePath),
            (nameof(LogoutPath), LogoutPath),
            (nameof(UserInfoPath), UserInfoPath)
        ];

        foreach (var (name, path) in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new InvalidOperationException($"{settingPrefix}.{name} must not be empty.");
            }
        }

        var clash = paths
            .GroupBy(entry => entry.Path.Trim('/'), StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (clash is not null)
        {
            throw new InvalidOperationException(
                $"{string.Join(" and ", clash.Select(entry => $"{settingPrefix}.{entry.Name}"))} are the same path '{clash.Key}'.");
        }
    }
}
