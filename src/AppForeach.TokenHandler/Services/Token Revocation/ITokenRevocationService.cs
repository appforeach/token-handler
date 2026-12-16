namespace AppForeach.TokenHandler.Services;

/// <summary>
/// Revokes tokens at the identity provider's token revocation endpoint (RFC 7009), as the BFF's OIDC client.
/// </summary>
public interface ITokenRevocationService
{
    /// <summary>
    /// Asks the identity provider to revoke <paramref name="refreshToken"/>.
    /// </summary>
    /// <returns><c>true</c> if the identity provider accepted the request; <c>false</c> on an error response or a
    /// network failure. Only cancellation throws.</returns>
    Task<bool> RevokeRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default);
}
