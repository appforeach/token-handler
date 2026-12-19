using Microsoft.Extensions.Caching.Distributed;
using System.Text.Json;
using Medallion.Threading;

namespace AppForeach.TokenHandler.Services;

public interface ICacheService
{
    ValueTask<T?> GetOrDefaultAsync<T>(string key, T? defaultValue = default, CancellationToken cancellationToken = default);
    ValueTask SetAsync<T>(string key, T value, CancellationToken cancellationToken = default);
    /// <summary>Stores an entry with an explicit lifetime when supported by the cache implementation.</summary>
    ValueTask SetWithExpirationAsync<T>(string key, T value, TimeSpan expiration, CancellationToken cancellationToken = default)
        => SetAsync(key, value, cancellationToken);
    ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default);
    Task<byte[]?> GetBytesAsync(string key, CancellationToken cancellationToken = default);
    Task SetBytesAsync(string key, byte[] value, DateTimeOffset? expiresAt = null, CancellationToken cancellationToken = default);
    Task RemoveBytesAsync(string key, CancellationToken cancellationToken = default);
    Task ExecuteWithLockAsync(string key, Func<CancellationToken, Task> operation, TimeSpan timeout, CancellationToken cancellationToken = default);
}

public sealed class CacheService(IDistributedCache distributedCache, IDistributedLockProvider lockProvider) : ICacheService
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan DefaultExpiration = TimeSpan.FromMinutes(5);

    public async ValueTask<T?> GetOrDefaultAsync<T>(string key, T? defaultValue = default, CancellationToken cancellationToken = default)
    {
        var value = await distributedCache.GetStringAsync(key, cancellationToken);
        return value is null ? defaultValue : JsonSerializer.Deserialize<T>(value, SerializerOptions);
    }

    public ValueTask SetAsync<T>(string key, T value, CancellationToken cancellationToken = default) => SetWithExpirationAsync(key, value, DefaultExpiration, cancellationToken);

    public async ValueTask SetWithExpirationAsync<T>(string key, T value, TimeSpan expiration, CancellationToken cancellationToken = default)
    {
        await distributedCache.SetStringAsync(key, JsonSerializer.Serialize(value, SerializerOptions), new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = expiration }, cancellationToken);
    }

    public async ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default) => await distributedCache.RemoveAsync(key, cancellationToken);

    public Task<byte[]?> GetBytesAsync(string key, CancellationToken cancellationToken = default) =>
        distributedCache.GetAsync(key, cancellationToken);

    public Task SetBytesAsync(string key, byte[] value, DateTimeOffset? expiresAt = null, CancellationToken cancellationToken = default)
    {
        var options = new DistributedCacheEntryOptions();
        if (expiresAt.HasValue)
            options.AbsoluteExpiration = expiresAt.Value;
        return distributedCache.SetAsync(key, value, options, cancellationToken);
    }

    public Task RemoveBytesAsync(string key, CancellationToken cancellationToken = default) =>
        distributedCache.RemoveAsync(key, cancellationToken);

    public async Task ExecuteWithLockAsync(string key, Func<CancellationToken, Task> operation, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var distributedLock = lockProvider.CreateLock($"TokenHandler_{key}:lock");
        await using var handle = await distributedLock.AcquireAsync(timeout, cancellationToken);
        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, handle.HandleLostToken);
        await operation(linkedCancellation.Token);
        linkedCancellation.Token.ThrowIfCancellationRequested();
    }
}

