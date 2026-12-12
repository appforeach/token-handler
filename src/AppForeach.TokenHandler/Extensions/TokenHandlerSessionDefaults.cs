namespace AppForeach.TokenHandler.Extensions;

/// <summary>
/// Names for the authentication scheme <see cref="ConfigurationExtensions.AddTokenHandler"/> registers for the token
/// handler session (the <c>session-id</c> cookie, or <c>Authorization: Bearer &lt;session id&gt;</c>).
/// </summary>
public static class TokenHandlerSessionDefaults
{
    /// <summary>
    /// The scheme: it authenticates a request whose session is in token storage, and answers a challenge with 401
    /// (no redirect to the identity provider). Use it in a policy to require a token handler session.
    /// </summary>
    public const string AuthenticationScheme = "TokenHandlerSession";

    /// <summary>Claim carrying the session id in the principal the scheme creates.</summary>
    public const string SessionIdClaimType = "token_handler_session";
}
