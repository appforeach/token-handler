using AppForeach.TokenHandler.Logging;
using AppForeach.TokenHandler.Keycloak;
using AppForeach.TokenHandler.Configuration;
using AppForeach.TokenHandler.Sessions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;

namespace AppForeach.TokenHandler.Tokens;

public interface ITokenService
{
    /// <summary>Gets the stored session access token.</summary>
    /// <returns>The access token, or <see langword="null"/> when the session is missing, expired, or has no access token.</returns>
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

public sealed class TokenService(
    ITokenStorageService tokenStorageService,
    IKeycloakClient keycloakClient,
    IOptions<TokenHandlerOptions> tokenHandlerOptions,
    IDateTimeProvider dateTimeProvider,
    ISessionLockService sessionLocks,
    SessionLifecycle sessionLifecycle,
    ILogger<TokenService> logger,
    ISessionService sessionService) : ITokenService
{

    public async Task<string?> GetAccessToken(string sessionId, CancellationToken cancellationToken = default)
    {
        await using var sessionLock = await sessionLocks.TryAcquireLockAsync(sessionId, cancellationToken);
        if (sessionLock is null)
            return null;

        var lockToken = sessionLock.CancellationToken;
        var tokenResponse = await tokenStorageService.GetAsync(sessionId, lockToken);
        lockToken.ThrowIfCancellationRequested();
        if (tokenResponse is null)
            return null;
        if (await ExpireIfNeededAsync(sessionId, tokenResponse, lockToken))
            return null;

        lockToken.ThrowIfCancellationRequested();
        return string.IsNullOrWhiteSpace(tokenResponse.AccessToken) ? null : tokenResponse.AccessToken;
    }

    private async Task<bool> ExpireIfNeededAsync(string sessionId, OpenIdConnectMessage tokens, CancellationToken cancellationToken)
    {
        if (!SessionLifecycle.IsExpired(tokens, tokenHandlerOptions.Value.RefreshTokenOptions.AbsoluteExpirationInMinutes, dateTimeProvider.GetUtcNow()))
            return false;

        await sessionLifecycle.ExpireAsync(sessionId, tokens, this, sessionService, cancellationToken);
        return true;
    }

    public bool ShouldRefresh(OpenIdConnectMessage tokenResponse)
    {
        ArgumentNullException.ThrowIfNull(tokenResponse);

        if (string.IsNullOrWhiteSpace(tokenResponse.AccessToken))
        {
            return false;
        }

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(tokenResponse.AccessToken);
        return jwt.ValidTo <= dateTimeProvider.GetUtcNow()
            .Add(tokenHandlerOptions.Value.AccessTokenOptions.RefreshBeforeExpirationInMinutes).UtcDateTime;
    }

    public async Task<OpenIdConnectMessage?> RefreshAsync(OpenIdConnectMessage tokenResponse, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tokenResponse);

        if (string.IsNullOrWhiteSpace(tokenResponse.RefreshToken))
        {
            logger.LogError(TokenHandlerEventIds.TokenRefreshFailed, "Cannot refresh the access token without a refresh token.");
            return null;
        }

        var refreshedToken = await keycloakClient.RefreshAsync(tokenResponse.RefreshToken, cancellationToken);
        if (refreshedToken is null)
            return null;

        refreshedToken.ExpiresAt = dateTimeProvider.GetUtcNow().AddSeconds(refreshedToken.ExpiresIn);

        if (string.IsNullOrWhiteSpace(refreshedToken.RefreshToken) || string.IsNullOrWhiteSpace(refreshedToken.IdToken))
            logger.LogDebug(TokenHandlerEventIds.RefreshDecision, "Retained credentials omitted by provider.");

        var result = new OpenIdConnectMessage
        {
            AccessToken = refreshedToken.AccessToken,
            RefreshToken = string.IsNullOrWhiteSpace(refreshedToken.RefreshToken) ? tokenResponse.RefreshToken : refreshedToken.RefreshToken,
            IdToken = string.IsNullOrWhiteSpace(refreshedToken.IdToken) ? tokenResponse.IdToken : refreshedToken.IdToken,
            TokenType = string.IsNullOrWhiteSpace(refreshedToken.TokenType) ? tokenResponse.TokenType : refreshedToken.TokenType,
            Scope = string.IsNullOrWhiteSpace(refreshedToken.Scope) ? tokenResponse.Scope : refreshedToken.Scope,
            ExpiresIn = refreshedToken.ExpiresIn > 0
                ? refreshedToken.ExpiresIn.ToString(CultureInfo.InvariantCulture)
                : tokenResponse.ExpiresIn
        };
        SessionLifecycle.PreserveExpiration(tokenResponse, result);
        return result;
    }

    public async Task<bool> RevokeRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(refreshToken);

        return await keycloakClient.RevokeRefreshTokenAsync(refreshToken, cancellationToken);
    }
}

