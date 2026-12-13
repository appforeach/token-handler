namespace AppForeach.TokenHandler.Extensions;

/// <summary>
/// Routes of the endpoints mapped by <see cref="TokenHandlerEndpointRouteBuilderExtensions.MapTokenHandlerEndpoints"/>.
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
}
