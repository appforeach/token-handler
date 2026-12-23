using System.Text.Json;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace AppForeach.TokenHandler.Tests.e2e.Tokens.Refresh;

internal sealed class RedisSessionReader : IDisposable
{
    private readonly RedisCache _cache;

    public RedisSessionReader()
    {
        var configuration = ConfigurationOptions.Parse("localhost:6379");
        configuration.ConnectTimeout = 3000;
        configuration.SyncTimeout = 3000;
        configuration.AsyncTimeout = 3000;
        configuration.ConnectRetry = 0;
        _cache = new RedisCache(Options.Create(new RedisCacheOptions
        {
            ConfigurationOptions = configuration,
            InstanceName = "TokenHandler_"
        }));
    }

    public async Task<HashSet<string>> ReadSessionIdsAsync(CancellationToken cancellationToken = default)
    {
        var bytes = await _cache.GetAsync("token-handler:sessions", cancellationToken);
        return bytes is null ? [] : JsonSerializer.Deserialize<HashSet<string>>(bytes) ?? [];
    }

    public async Task<string?> ReadAccessTokenAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        var bytes = await _cache.GetAsync("token-handler:token:" + sessionId, cancellationToken);
        if (bytes is null)
            return null;

        using var document = JsonDocument.Parse(bytes);
        return document.RootElement.TryGetProperty("access_token", out var token) ? token.GetString() : null;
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

    public void Dispose() => _cache.Dispose();
}
