using System.Text.Json;
using AppForeach.TokenHandler.Configuration;
using AppForeach.TokenHandler.Sessions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace AppForeach.TokenHandler.Tests.e2e.Sessions;

internal sealed class RedisSessionReader : IAsyncDisposable
{
    private readonly ServiceProvider _services = CreateServices();
    private IDistributedCache Cache => _services.GetRequiredService<IDistributedCache>();

    private static ServiceProvider CreateServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddExpiringTokensRefreshInfrastructure(options =>
        {
            options.CacheOptions.RedisConnectionString =
                "localhost:6379,connectTimeout=3000,syncTimeout=3000,asyncTimeout=3000,connectRetry=0";
            options.ConfigureOidcOptions = oidc =>
            {
                oidc.Authority = "http://localhost:8080/realms/poc";
                oidc.ClientId = "bff";
                oidc.ClientSecret = "your-client-secret-here";
            };
        });
        return services.BuildServiceProvider();
    }

    public async Task<HashSet<string>> ReadSessionIdsAsync(CancellationToken cancellationToken = default)
    {
        var bytes = await Cache.GetAsync("token-handler:sessions", cancellationToken);
        return bytes is null ? [] : JsonSerializer.Deserialize<HashSet<string>>(bytes) ?? [];
    }

    public async Task<string> IdentifyNewSessionAsync(HashSet<string> existingSessions)
    {
        var newSessions = (await ReadSessionIdsAsync()).Except(existingSessions, StringComparer.Ordinal).ToArray();
        newSessions.Length.ShouldBe(1, "Expected exactly one new session from the browser login. Avoid concurrent logins on the E2E stack.");
        return newSessions[0];
    }

    public async Task<OpenIdConnectMessage?> ReadTokenResponseAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        var bytes = await Cache.GetAsync("token-handler:token:" + sessionId, cancellationToken);
        if (bytes is null)
            return null;

        var parameters = JsonSerializer.Deserialize<Dictionary<string, string>>(bytes);
        if (parameters is null)
            return null;

        var response = new OpenIdConnectMessage();
        foreach (var (key, value) in parameters)
            response.SetParameter(key, value);
        return response;
    }

    public async Task<string?> ReadAccessTokenAsync(string sessionId, CancellationToken cancellationToken = default) =>
        (await ReadTokenResponseAsync(sessionId, cancellationToken))?.AccessToken;

    public Task<byte[]?> ReadTicketAsync(string sessionId, CancellationToken cancellationToken = default) =>
        Cache.GetAsync("token-handler:ticket:" + sessionId, cancellationToken);

    public async Task RemoveRecordAsync(string sessionId, bool ticket)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var sessionLock = await _services.GetRequiredService<ISessionLockService>()
            .AcquireLockAsync(sessionId, deadline.Token);
        var key = ticket ? "token-handler:ticket:" : "token-handler:token:";
        await Cache.RemoveAsync(key + sessionId, sessionLock.CancellationToken);
    }

    public async Task RemoveSessionAsync(string sessionId)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var sessionLock = await _services.GetRequiredService<ISessionLockService>()
            .AcquireLockAsync(sessionId, deadline.Token);
        await _services.GetRequiredService<ISessionService>().RemoveAsync(sessionId, sessionLock.CancellationToken);
    }

    public async Task WaitForChangedAccessTokenAsync(string sessionId, string originalToken, TimeSpan timeout)
    {
        using var deadline = new CancellationTokenSource(timeout);
        try
        {
            while (true)
            {
                var token = await ReadAccessTokenAsync(sessionId, deadline.Token);
                if (!string.IsNullOrWhiteSpace(token) && !string.Equals(token, originalToken, StringComparison.Ordinal))
                    return;

                await Task.Delay(50, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            throw new System.TimeoutException("The hosted refresh scheduler did not store a new access token for the session in time.");
        }
    }

    public ValueTask DisposeAsync() => _services.DisposeAsync();
}
