using AppForeach.TokenHandler.Logging;
using AppForeach.TokenHandler.Tokens;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using System.Globalization;

namespace AppForeach.TokenHandler.Sessions;

public sealed class SessionLifecycle(ILogger<SessionLifecycle> logger)
{
    internal const string ExpirationParameter = "token-handler:absolute-expiration";
    private static readonly TimeSpan RevocationTimeout = TimeSpan.FromSeconds(5);

    internal static bool IsExpired(OpenIdConnectMessage tokens, TimeSpan lifetime, DateTimeOffset now)
    {
        var expiration = tokens.GetParameter(ExpirationParameter);
        if (expiration is null)
            return lifetime > TimeSpan.Zero;

        return !DateTimeOffset.TryParseExact(expiration, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var deadline)
            || now >= deadline;
    }

    internal static void PreserveExpiration(OpenIdConnectMessage original, OpenIdConnectMessage refreshed)
    {
        var expiration = original.GetParameter(ExpirationParameter);
        if (expiration is not null)
            refreshed.SetParameter(ExpirationParameter, expiration);
    }

    internal async Task ExpireAsync(string sessionId, OpenIdConnectMessage tokens, ITokenService tokenService,
        ISessionService sessionService, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(tokens.RefreshToken))
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RevocationTimeout);
            try
            {
                await tokenService.RevokeRefreshTokenAsync(tokens.RefreshToken, timeout.Token);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError(TokenHandlerEventIds.RevocationFailed, ex, "Failed to revoke the refresh token during expiration of session {SessionId}.", sessionId);
            }
        }

        await sessionService.RemoveAsync(sessionId, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        logger.LogInformation(TokenHandlerEventIds.SessionExpired, "Expired session {SessionId}.", sessionId);
    }
}
