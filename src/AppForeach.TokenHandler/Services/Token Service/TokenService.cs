using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace AppForeach.TokenHandler.Services;

public sealed class TokenService(
    ITokenStorageService tokenStorageService,
    ITokenRefreshService tokenRefreshService) : ITokenService
{
    public async Task<OpenIdConnectMessage?> GetAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        var tokenResponse = await tokenStorageService.GetAsync(sessionId, cancellationToken);
        if (tokenResponse is null)
        {
            return null;
        }

        var currentTokenResponse = await RefreshTokenIfNeededAsync(sessionId, tokenResponse, cancellationToken);
        return string.IsNullOrWhiteSpace(currentTokenResponse?.AccessToken) ? null : currentTokenResponse;
    }

    // TODO: Decide whether to remove this request-time refresh method when hot access-token refresh is introduced.
    private async Task<OpenIdConnectMessage?> RefreshTokenIfNeededAsync(
        string sessionId,
        OpenIdConnectMessage tokenResponse,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        if (tokenRefreshService.ShouldRefresh(tokenResponse, now))
        {
            var refreshedToken = await tokenRefreshService.RefreshAsync(tokenResponse, cancellationToken);
            if (refreshedToken is not null)
            {
                await tokenStorageService.StoreAsync(sessionId, refreshedToken, cancellationToken);
                return refreshedToken;
            }

            return null;
        }

        return tokenResponse;
    }
}
