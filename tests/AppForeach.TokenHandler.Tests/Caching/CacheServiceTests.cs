using AppForeach.TokenHandler.Caching;
using Microsoft.Extensions.Caching.Distributed;
using Moq;

namespace AppForeach.TokenHandler.Tests.Caching;

public class CacheServiceTests
{
    [Fact]
    public async Task SetWithExpirationAsync_DefaultInterfaceImplementationDelegatesToTypedSet()
    {
        using var cancellation = new CancellationTokenSource();
        var cache = new Mock<ICacheService> { CallBase = true };
        cache.Setup(service => service.SetAsync("key", 42, cancellation.Token)).Returns(ValueTask.CompletedTask);

        await cache.Object.SetWithExpirationAsync("key", 42, TimeSpan.FromMinutes(10), cancellation.Token);

        cache.Verify(service => service.SetAsync("key", 42, cancellation.Token), Times.Once);
    }

    [Fact]
    public async Task TypedOperations_RoundTripValuesAndUseDefaultOnMiss()
    {
        var distributed = new RecordingDistributedCache();
        var cache = CreateCache(distributed);

        (await cache.GetOrDefaultAsync("missing", "fallback")).ShouldBe("fallback");
        await cache.SetAsync("value", new Payload("saved"));
        (await cache.GetOrDefaultAsync<Payload>("value")).ShouldBe(new Payload("saved"));
        distributed.Options["value"].AbsoluteExpirationRelativeToNow.ShouldBe(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task TypedSetWithExpiration_UsesCustomRelativeLifetime()
    {
        var distributed = new RecordingDistributedCache();
        await CreateCache(distributed).SetWithExpirationAsync("value", 42, TimeSpan.FromMinutes(12));

        (await CreateCache(distributed).GetOrDefaultAsync<int>("value")).ShouldBe(42);
        distributed.Options["value"].AbsoluteExpirationRelativeToNow.ShouldBe(TimeSpan.FromMinutes(12));
    }

    [Fact]
    public async Task ByteOperations_PreserveRawBytesAndAbsoluteExpiration()
    {
        var distributed = new RecordingDistributedCache();
        var cache = CreateCache(distributed);
        var bytes = new byte[] { 0, 1, 255 };
        var expiry = DateTimeOffset.UtcNow.AddMinutes(8);

        await cache.SetBytesAsync("bytes", bytes, expiry);

        (await cache.GetBytesAsync("bytes")).ShouldBe(bytes);
        distributed.Options["bytes"].AbsoluteExpiration.ShouldBe(expiry);
        await cache.RemoveBytesAsync("bytes");
        (await cache.GetBytesAsync("bytes")).ShouldBeNull();
    }

    [Fact]
    public async Task CacheFailures_PropagateToCaller()
    {
        var distributed = new RecordingDistributedCache { Failure = new IOException("redis down") };

        (await Should.ThrowAsync<IOException>(async () => await CreateCache(distributed).GetOrDefaultAsync<string>("key"))).ShouldBeOfType<IOException>();
        (await Should.ThrowAsync<IOException>(async () => await CreateCache(distributed).SetAsync("key", "value"))).ShouldBeOfType<IOException>();
        (await Should.ThrowAsync<IOException>(() => CreateCache(distributed).RemoveBytesAsync("key"))).ShouldBeOfType<IOException>();
    }

    [Fact]
    public async Task InvalidJsonPropagatesToCaller()
    {
        var distributed = new RecordingDistributedCache();
        distributed.Set("secret", "secret"u8.ToArray(), new DistributedCacheEntryOptions());
        var cache = new CacheService(distributed);

        await Should.ThrowAsync<System.Text.Json.JsonException>(async () =>
            await cache.GetOrDefaultAsync<string>("secret"));
    }

    private static ICacheService CreateCache(IDistributedCache distributed) => new CacheService(distributed);

    private sealed record Payload(string Name);

    private sealed class RecordingDistributedCache : IDistributedCache
    {
        private readonly Dictionary<string, byte[]> _values = new(StringComparer.Ordinal);
        public Dictionary<string, DistributedCacheEntryOptions> Options { get; } = new(StringComparer.Ordinal);
        public Exception? Failure { get; init; }
        public byte[]? Get(string key) { ThrowIfFailed(); return _values.GetValueOrDefault(key); }
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) { token.ThrowIfCancellationRequested(); return Task.FromResult(Get(key)); }
        public void Refresh(string key) => ThrowIfFailed();
        public Task RefreshAsync(string key, CancellationToken token = default) { token.ThrowIfCancellationRequested(); Refresh(key); return Task.CompletedTask; }
        public void Remove(string key) { ThrowIfFailed(); _values.Remove(key); }
        public Task RemoveAsync(string key, CancellationToken token = default) { token.ThrowIfCancellationRequested(); Remove(key); return Task.CompletedTask; }
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) { ThrowIfFailed(); _values[key] = value; Options[key] = options; }
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) { token.ThrowIfCancellationRequested(); Set(key, value, options); return Task.CompletedTask; }
        private void ThrowIfFailed() { if (Failure is not null) throw Failure; }
    }
}
