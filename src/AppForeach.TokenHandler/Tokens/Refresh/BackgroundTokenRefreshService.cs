using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace AppForeach.TokenHandler.Tokens.Refresh;

public interface IBackgroundTokenRefreshService
{
    Task HandleAsync(CancellationToken cancellationToken);
}

internal class BackgroundTokenRefreshService(
    ITokenStorageService tokenStorageService,
    ISessionService sessionService,
    ITokenService tokenService,
    ILogger<BackgroundTokenRefreshService> logger,
    ISessionLockService sessionLocks,
    IOptions<TokenHandlerOptions>? options = null,
    IDateTimeProvider? clock = null) : IBackgroundTokenRefreshService
{
    private readonly TimeSpan _absoluteLifetime = options?.Value.RefreshTokenOptions.AbsoluteExpirationInMinutes ?? TimeSpan.Zero;
    private readonly IDateTimeProvider _clock = clock ?? new DateTimeProvider();

    public async Task HandleAsync(CancellationToken cancellationToken)
    {
        var sessionIds = await tokenStorageService.GetSessionIdsAsync(cancellationToken);
        logger.LogInformation("Checking {SessionCount} sessions for proactive token refresh.", sessionIds.Count);
        logger.LogDebug("Session IDs to check for token refresh: {SessionIds}.", string.Join(",", sessionIds));

        foreach (var sessionId in sessionIds)
        {
            try
            {
                await using var sessionLock = await sessionLocks.TryAcquireLockAsync(sessionId, cancellationToken);
                if (sessionLock is null)
                    continue;

                await RefreshSessionAsync(sessionId, sessionLock.CancellationToken);
                sessionLock.CancellationToken.ThrowIfCancellationRequested();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Token refresh failed for session {SessionId}.", sessionId);
            }
        }
    }

    private async Task RefreshSessionAsync(string sessionId, CancellationToken cancellationToken)
    {
        var tokenResponse = await tokenStorageService.GetAsync(sessionId, cancellationToken);
        if (tokenResponse is null)
        {
            await sessionService.RemoveAsync(sessionId, cancellationToken);
            logger.LogInformation("Removed a stale session whose cached token response was missing.");
            return;
        }

        if (await ExpireIfNeededAsync(sessionId, tokenResponse, cancellationToken))
            return;

        if (!tokenService.ShouldRefresh(tokenResponse))
        {
            logger.LogDebug("Token for session {SessionId} does not need refresh.", sessionId);
            return;
        }

        var refreshedToken = await tokenService.RefreshAsync(tokenResponse, cancellationToken);
        if (refreshedToken is null)
        {
            logger.LogWarning("Token refresh failed for session {SessionId}.", sessionId);
            await ExpireIfNeededAsync(sessionId, tokenResponse, cancellationToken);
            return;
        }

        SessionLifecycle.PreserveExpiration(tokenResponse, refreshedToken);
        if (await ExpireIfNeededAsync(sessionId, refreshedToken, cancellationToken))
            return;

        cancellationToken.ThrowIfCancellationRequested();
        await tokenStorageService.StoreAsync(sessionId, refreshedToken, cancellationToken);
        logger.LogInformation("Refreshed token for session {SessionId}.", sessionId);
    }

    private async Task<bool> ExpireIfNeededAsync(string sessionId, OpenIdConnectMessage tokens, CancellationToken cancellationToken)
    {
        if (!SessionLifecycle.IsExpired(tokens, _absoluteLifetime, _clock.GetUtcNow()))
            return false;

        await SessionLifecycle.ExpireAsync(sessionId, tokens, tokenService, sessionService, tokenStorageService, logger, cancellationToken);
        return true;
    }
}

