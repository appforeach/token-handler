namespace AppForeach.TokenHandler.Endpoints;

//TODO destroy this, 3 fields pure for tests, method naming can be moved. DefaultRouteKey should become an option

/// <summary>Names of the token handler endpoints.</summary>
internal static class TokenHandlerEndpoints
{
    /// <summary>Endpoint names for the default route prefix; see <see cref="EndpointName"/>.</summary>
    public const string LoginEndpointName = "TokenHandler.Login";
    public const string LogoutEndpointName = "TokenHandler.Logout";
    public const string UserInfoEndpointName = "TokenHandler.UserInfo";

    private const string DefaultRouteKey = "TokenHandler";

    /// <summary>
    /// Endpoint names must be unique in an app, so they include the route prefix unless it is the default
    /// <c>/TokenHandler</c>: <c>TokenHandler.Login</c>, or e.g. <c>TokenHandler[/bff].Login</c>.
    /// </summary>
    public static string EndpointName(string routePrefix, string endpoint)
    {
        var routeKey = routePrefix.Trim('/');
        return string.Equals(routeKey, DefaultRouteKey, StringComparison.OrdinalIgnoreCase)
            ? $"{DefaultRouteKey}.{endpoint}"
            : $"{DefaultRouteKey}[/{routeKey}].{endpoint}";
    }
}
