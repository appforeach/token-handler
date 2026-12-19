using AppForeach.TokenHandler.Extensions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;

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
}

public sealed class CacheService(HybridCache hybridCache, IDistributedCache distributedCache) : ICacheService
{
    public ValueTask<T?> GetOrDefaultAsync<T>(string key, T? defaultValue = default, CancellationToken cancellationToken = default) =>
        hybridCache.GetOrDefaultAsync(key, defaultValue, cancellationToken);

    public ValueTask SetAsync<T>(string key, T value, CancellationToken cancellationToken = default) =>
        hybridCache.SetAsync(key, value, cancellationToken: cancellationToken);

    public ValueTask SetWithExpirationAsync<T>(string key, T value, TimeSpan expiration, CancellationToken cancellationToken = default) =>
        hybridCache.SetAsync(key, value, new HybridCacheEntryOptions { Expiration = expiration }, cancellationToken: cancellationToken);

    public ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default) =>
        hybridCache.RemoveAsync(key, cancellationToken);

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
}

