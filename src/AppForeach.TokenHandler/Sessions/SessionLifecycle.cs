using AppForeach.TokenHandler.Tokens;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using System.Globalization;

namespace AppForeach.TokenHandler.Sessions;

internal static class SessionLifecycle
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

    internal static async Task ExpireAsync(string sessionId, OpenIdConnectMessage tokens, ITokenService tokenService,
        ISessionService? sessionService, ITokenStorageService tokenStorage, ILogger? logger, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(tokens.RefreshToken))
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RevocationTimeout);
            try
            {
                if (!await tokenService.RevokeRefreshTokenAsync(tokens.RefreshToken, timeout.Token))
                    logger?.LogWarning("The identity provider did not revoke the expired session's refresh token.");
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger?.LogWarning(exception, "Revoking the expired session's refresh token failed.");
            }
        }

        if (sessionService is not null)
            await sessionService.RemoveAsync(sessionId, cancellationToken);
        else
            await tokenStorage.RemoveAsync(sessionId, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        logger?.LogInformation("Removed expired session {SessionId}.", sessionId);
    }
}
