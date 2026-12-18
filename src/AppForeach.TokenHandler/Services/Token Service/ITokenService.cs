using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace AppForeach.TokenHandler.Services;

public interface ITokenService
{
    /// <summary>Gets the session access token, refreshing and storing it when it is within the configured refresh window.</summary>
    /// <returns>The access token, or <see langword="null"/> when the session is missing or refresh fails.</returns>
    Task<string?> GetAccessToken(string sessionId, CancellationToken cancellationToken = default);

    /// <summary>Determines whether the access token is within the configured refresh window.</summary>
    bool ShouldRefresh(OpenIdConnectMessage tokenResponse);

    /// <summary>Exchanges the refresh token for a new token response.</summary>
    /// <returns>The refreshed response, or <see langword="null"/> when no refresh token exists or the exchange fails.</returns>
    /// <remarks>Cancellation is propagated to the token endpoint request.</remarks>
    Task<OpenIdConnectMessage?> RefreshAsync(OpenIdConnectMessage tokenResponse, CancellationToken cancellationToken = default);

    /// <summary>Asks the identity provider to revoke a refresh token.</summary>
    /// <returns><see langword="true"/> if the identity provider accepts the request; otherwise, <see langword="false"/>.</returns>
    /// <remarks>HTTP and network failures return <see langword="false"/>. Cancellation is propagated.</remarks>
    Task<bool> RevokeRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default);
}
