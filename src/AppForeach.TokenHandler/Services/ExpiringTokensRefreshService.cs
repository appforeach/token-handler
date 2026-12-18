using Microsoft.Extensions.Logging;

namespace AppForeach.TokenHandler.Services.Expiring_Sessions_Refresh;

public interface IExpiringTokensRefreshService
{
    Task HandleAsync(CancellationToken cancellationToken);
}

internal class ExpiringTokensRefreshService(
    ITokenStorageService tokenStorageService,
    ISessionService sessionService,
    ITokenService tokenService,
    ILogger<ExpiringTokensRefreshService> logger) : IExpiringTokensRefreshService
{
    public async Task HandleAsync(CancellationToken cancellationToken)
    {
        var sessionIds = await tokenStorageService.GetSessionIdsAsync(cancellationToken);
        logger.LogDebug("Found {SessionCount} sessions to check for token refresh.", sessionIds.Count);
        logger.LogDebug("Session IDs to check for token refresh: {SessionIds}.", string.Join(",", sessionIds));

        foreach (var sessionId in sessionIds)
        {
            try
            {
                var tokenResponse = await tokenStorageService.GetAsync(sessionId, cancellationToken);
                if (tokenResponse is null)
                {
                    //do we need to remove sessionId from index if tokenResponse is null? probably yes, to avoid trying to refresh every time.
                    await sessionService.RemoveAsync(sessionId, cancellationToken);
                    continue;
                }

                if (!tokenService.ShouldRefresh(tokenResponse))
                {
                    logger.LogDebug("Token for session {SessionId} does not need refresh.", sessionId);
                    continue;
                }

                var refreshedToken = await tokenService.RefreshAsync(tokenResponse, cancellationToken);
                if (refreshedToken is null)
                {
                    logger.LogWarning("Token refresh failed for session {SessionId}.", sessionId);
                    continue;
                }

                await tokenStorageService.StoreAsync(sessionId, refreshedToken, cancellationToken);
                logger.LogInformation("Refreshed token for session {SessionId}.", sessionId);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Token refresh failed for session {SessionId}.", sessionId);
            }
        }
    }
}

