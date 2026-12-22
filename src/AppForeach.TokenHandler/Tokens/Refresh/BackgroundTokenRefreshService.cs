using AppForeach.TokenHandler.Sessions;
using Microsoft.Extensions.Logging;

namespace AppForeach.TokenHandler.Tokens.Refresh;

public interface IBackgroundTokenRefreshService
{
    Task HandleAsync(CancellationToken cancellationToken);
}

internal class BackgroundTokenRefreshService(
    ITokenStorageService tokenStorageService,
    ISessionService sessionService,
    ITokenService tokenService,
    ILogger<BackgroundTokenRefreshService> logger) : IBackgroundTokenRefreshService
{
    public async Task HandleAsync(CancellationToken cancellationToken)
    {
        var sessionIds = await tokenStorageService.GetSessionIdsAsync(cancellationToken);
        logger.LogInformation("Checking {SessionCount} sessions for proactive token refresh.", sessionIds.Count);
        logger.LogDebug("Session IDs to check for token refresh: {SessionIds}.", string.Join(",", sessionIds));

        foreach (var sessionId in sessionIds)
        {
            try
            {
                var tokenResponse = await tokenStorageService.GetAsync(sessionId, cancellationToken);
                if (tokenResponse is null)
                {
                    // Remove stale sessions from the ticket store and session index.
                    await sessionService.RemoveAsync(sessionId, cancellationToken);
                    logger.LogInformation("Removed a stale session whose cached token response was missing.");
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

