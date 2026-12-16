namespace AppForeach.TokenHandler.Options;

/// <summary>
/// Routes of the token handler endpoints. Set them through <see cref="TokenHandlerOptions.EndpointOptions"/> in
/// <c>AddTokenHandler</c>; <c>UseTokenHandler</c> reads them once to map the endpoints, so later changes are ignored.
/// The paths are relative to <see cref="RoutePrefix"/>.
/// </summary>
public sealed class EndpointOptions
{
    /// <summary>Prefix shared by all token handler endpoints. Default <c>/TokenHandler</c>.</summary>
    public string RoutePrefix { get; set; } = "/TokenHandler";

    /// <summary>Starts the OIDC login (challenge on the <c>oidc</c> scheme). Default <c>authorize</c>.</summary>
    public string AuthorizePath { get; set; } = "authorize";

    /// <summary>Removes the session and signs out. Default <c>logout</c>.</summary>
    public string LogoutPath { get; set; } = "logout";

    /// <summary>User information (placeholder). Default <c>userinfo</c>.</summary>
    public string UserInfoPath { get; set; } = "userinfo";
}
