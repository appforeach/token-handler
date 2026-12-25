using AppForeach.TokenHandler.Logging;
using Microsoft.Extensions.Logging;
using AppForeach.TokenHandler.Caching;
using AppForeach.TokenHandler.Configuration;
using AppForeach.TokenHandler.Tokens;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;

namespace AppForeach.TokenHandler.Sessions;

public interface ITokenStorageService
{
    Task<string> StoreAsync(OpenIdConnectMessage tokenResponse, CancellationToken cancellationToken = default);
    Task StoreAsync(string sessionId, OpenIdConnectMessage tokenResponse, CancellationToken cancellationToken = default);
    ValueTask<OpenIdConnectMessage?> GetAsync(string sessionId, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<string>> GetSessionIdsAsync(CancellationToken cancellationToken = default);
    Task RemoveAsync(string sessionId, CancellationToken cancellationToken = default);
}

public class TokenStorageService(
    ICacheService cacheService,
    ISessionLockService sessionLockService,
    ILogger<TokenStorageService> logger,
    IOptions<TokenHandlerOptions> tokenHandlerOptions,
    IDateTimeProvider dateTimeProvider) : ITokenStorageService
{
    internal const string SessionIndexCacheKey = "token-handler:sessions";

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan RefreshRetryWindow = TimeSpan.FromMinutes(5);

    public async Task<string> StoreAsync(OpenIdConnectMessage tokenResponse, CancellationToken cancellationToken = default)
    {
        var sessionId = Guid.NewGuid().ToString();
        ArgumentNullException.ThrowIfNull(tokenResponse);
        var parameters = new Dictionary<string, string>(tokenResponse.Parameters);
        parameters.Remove(SessionLifecycle.ExpirationParameter);
        if (tokenHandlerOptions.Value.RefreshTokenOptions.AbsoluteExpirationInMinutes is { } absoluteLifetime && absoluteLifetime > TimeSpan.Zero)
            parameters[SessionLifecycle.ExpirationParameter] = dateTimeProvider.GetUtcNow().Add(absoluteLifetime).ToString("O", CultureInfo.InvariantCulture);

        await using var sessionLock = await sessionLockService.AcquireLockAsync(sessionId, cancellationToken);
        await StoreParametersAsync(sessionId, tokenResponse, parameters, sessionLock.CancellationToken, isNew: true);
        sessionLock.CancellationToken.ThrowIfCancellationRequested();
        return sessionId;
    }

    public async Task StoreAsync(string sessionId, OpenIdConnectMessage tokenResponse, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(tokenResponse);

        var parameters = new Dictionary<string, string>(tokenResponse.Parameters);
        await StoreParametersAsync(sessionId, tokenResponse, parameters, cancellationToken);
    }

    private async Task StoreParametersAsync(string sessionId, OpenIdConnectMessage tokenResponse, Dictionary<string, string> parameters,
        CancellationToken cancellationToken, bool isNew = false)
    {
        await using var indexLock = await sessionLockService.AcquireIndexLockAsync(cancellationToken);
        var lockToken = indexLock.CancellationToken;
        if (isNew)
        {
            // Index the new session first so a failed cache write cannot leave an unindexed persistent token.
            await UpdateSessionIndexAsync(sessionId, ActionWithSession.Add, lockToken);
        }
        else
        {
            var existing = await GetTokenAsync(sessionId, lockToken);
            var expiration = existing?.GetParameter(SessionLifecycle.ExpirationParameter);
            if (expiration is not null)
                parameters[SessionLifecycle.ExpirationParameter] = expiration;
        }

        if (parameters.ContainsKey(SessionLifecycle.ExpirationParameter))
            await cacheService.SetUntilRemovedAsync(GetTokenKey(sessionId), parameters, lockToken);
        else
            await cacheService.SetWithExpirationAsync(GetTokenKey(sessionId), parameters, GetTokenRetention(sessionId, tokenResponse), lockToken);

        lockToken.ThrowIfCancellationRequested();
        if (!isNew)
            await UpdateSessionIndexAsync(sessionId, ActionWithSession.Add, lockToken);

        lockToken.ThrowIfCancellationRequested();
    }

    public ValueTask<OpenIdConnectMessage?> GetAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        return GetTokenAsync(sessionId, cancellationToken);
    }

    private async ValueTask<OpenIdConnectMessage?> GetTokenAsync(string sessionId, CancellationToken cancellationToken)
    {
        var parameters = await cacheService.GetOrDefaultAsync<Dictionary<string, string>>(GetTokenKey(sessionId), default, cancellationToken);
        if (parameters is null)
        {
            return null;
        }

        var tokenResponse = new OpenIdConnectMessage();
        foreach (var (key, value) in parameters)
        {
            tokenResponse.SetParameter(key, value);
        }

        return tokenResponse;
    }

    private static string GetTokenKey(string sessionId) => "token-handler:token:" + sessionId;

    private TimeSpan GetTokenRetention(string sessionId, OpenIdConnectMessage tokenResponse)
    {
        // Keep the refresh token available past access-token expiry so polling can refresh it.
        // Keep the response available through the refresh window even when the access token has expired.
        var jwtHandler = new JwtSecurityTokenHandler();
        try
        {
            if (jwtHandler.CanReadToken(tokenResponse.AccessToken))
            {
                var expiresAt = jwtHandler.ReadJwtToken(tokenResponse.AccessToken).ValidTo;
                if (expiresAt != DateTime.MinValue)
                {
                    var remaining = expiresAt - DateTime.UtcNow;
                    return (remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero) + RefreshRetryWindow;
                }
            }
        }
        catch (Exception exception) when (exception is ArgumentException or SecurityTokenException)
        {
            // Fall back to the token response lifetime when the access token cannot be parsed.
        }

        logger.LogDebug(TokenHandlerEventIds.RetentionFallback, "JWT lifetime unavailable for session {SessionId}; using response or retry window.", sessionId);
        if (int.TryParse(tokenResponse.ExpiresIn, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds > 0)
        {
            return TimeSpan.FromSeconds(seconds) + RefreshRetryWindow;
        }

        return RefreshRetryWindow;
    }

    public async Task<IReadOnlyCollection<string>> GetSessionIdsAsync(CancellationToken cancellationToken = default)
    {
        var sessionIds = await ReadSessionIdsAsync(cancellationToken);
        return sessionIds.OrderBy(id => id, StringComparer.Ordinal).ToArray();
    }

    public async Task RemoveAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        await using var indexLock = await sessionLockService.AcquireIndexLockAsync(cancellationToken);
        var lockToken = indexLock.CancellationToken;
        await cacheService.RemoveAsync(GetTokenKey(sessionId), lockToken);
        lockToken.ThrowIfCancellationRequested();
        await UpdateSessionIndexAsync(sessionId, ActionWithSession.Remove, lockToken);
        lockToken.ThrowIfCancellationRequested();
    }

    private async Task UpdateSessionIndexAsync(string sessionId, ActionWithSession action, CancellationToken cancellationToken)
    {
        var sessionIds = await ReadSessionIdsAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (action == ActionWithSession.Add)
        {
            sessionIds.Add(sessionId);
        }
        else
        {
            sessionIds.Remove(sessionId);
        }

        var payload = JsonSerializer.SerializeToUtf8Bytes(sessionIds, SerializerOptions);
        await cacheService.SetBytesAsync(SessionIndexCacheKey, payload, cancellationToken: cancellationToken);
    }

    private async Task<HashSet<string>> ReadSessionIdsAsync(CancellationToken cancellationToken)
    {
        var payload = await cacheService.GetBytesAsync(SessionIndexCacheKey, cancellationToken);
        if (payload is null || payload.Length == 0)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        return JsonSerializer.Deserialize<HashSet<string>>(payload, SerializerOptions)
            ?? new HashSet<string>(StringComparer.Ordinal);
    }

    enum ActionWithSession
    {
        Add,
        Remove
    }
}

