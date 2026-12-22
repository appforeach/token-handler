using AppForeach.TokenHandler.Caching;
using Medallion.Threading;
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

        Assert.Equal("fallback", await cache.GetOrDefaultAsync("missing", "fallback"));
        await cache.SetAsync("value", new Payload("saved"));
        Assert.Equal(new Payload("saved"), await cache.GetOrDefaultAsync<Payload>("value"));
        Assert.Equal(TimeSpan.FromMinutes(5), distributed.Options["value"].AbsoluteExpirationRelativeToNow);
    }

    [Fact]
    public async Task TypedSetWithExpiration_UsesCustomRelativeLifetime()
    {
        var distributed = new RecordingDistributedCache();
        await CreateCache(distributed).SetWithExpirationAsync("value", 42, TimeSpan.FromMinutes(12));

        Assert.Equal(42, await CreateCache(distributed).GetOrDefaultAsync<int>("value"));
        Assert.Equal(TimeSpan.FromMinutes(12), distributed.Options["value"].AbsoluteExpirationRelativeToNow);
    }

    [Fact]
    public async Task ByteOperations_PreserveRawBytesAndAbsoluteExpiration()
    {
        var distributed = new RecordingDistributedCache();
        var cache = CreateCache(distributed);
        var bytes = new byte[] { 0, 1, 255 };
        var expiry = DateTimeOffset.UtcNow.AddMinutes(8);

        await cache.SetBytesAsync("bytes", bytes, expiry);

        Assert.Equal(bytes, await cache.GetBytesAsync("bytes"));
        Assert.Equal(expiry, distributed.Options["bytes"].AbsoluteExpiration);
        await cache.RemoveBytesAsync("bytes");
        Assert.Null(await cache.GetBytesAsync("bytes"));
    }

    [Fact]
    public async Task CacheFailures_PropagateToCaller()
    {
        var distributed = new RecordingDistributedCache { Failure = new IOException("redis down") };

        await Assert.ThrowsAsync<IOException>(async () => await CreateCache(distributed).GetOrDefaultAsync<string>("key"));
        await Assert.ThrowsAsync<IOException>(async () => await CreateCache(distributed).SetAsync("key", "value"));
        await Assert.ThrowsAsync<IOException>(() => CreateCache(distributed).RemoveBytesAsync("key"));
    }

    [Fact]
    public async Task ExecuteWithLockAsync_RunsOperationAndReleasesHandleAfterFailure()
    {
        var lost = new CancellationTokenSource();
        var handle = new Mock<IDistributedSynchronizationHandle>();
        handle.SetupGet(item => item.HandleLostToken).Returns(lost.Token);
        var released = false;
        handle.Setup(item => item.DisposeAsync()).Callback(() => released = true).Returns(ValueTask.CompletedTask);
        var distributedLock = new Mock<IDistributedLock>();
        distributedLock.Setup(item => item.AcquireAsync(It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<IDistributedSynchronizationHandle>(handle.Object));
        var provider = new Mock<IDistributedLockProvider>();
        provider.Setup(item => item.CreateLock("TokenHandler_index:lock")).Returns(distributedLock.Object);
        var cache = new CacheService(new RecordingDistributedCache(), provider.Object);
        var called = false;

        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.ExecuteWithLockAsync("index", _ =>
        {
            called = true;
            throw new InvalidOperationException("failed mutation");
        }, TimeSpan.FromSeconds(5)));

        Assert.True(called);
        Assert.True(released);
        distributedLock.Verify(item => item.AcquireAsync(TimeSpan.FromSeconds(5), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteWithLockAsync_DoesNotRunOperationWhenAcquisitionTimesOut()
    {
        var distributedLock = new Mock<IDistributedLock>();
        distributedLock.Setup(item => item.AcquireAsync(It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("timed out"));
        var provider = new Mock<IDistributedLockProvider>();
        provider.Setup(item => item.CreateLock(It.IsAny<string>())).Returns(distributedLock.Object);
        var called = false;

        await Assert.ThrowsAsync<TimeoutException>(() => new CacheService(new RecordingDistributedCache(), provider.Object)
            .ExecuteWithLockAsync("index", _ => { called = true; return Task.CompletedTask; }, TimeSpan.FromSeconds(5)));

        Assert.False(called);
    }

    [Fact]
    public async Task ExecuteWithLockAsync_PropagatesDetectedOwnershipLossAndReleasesHandle()
    {
        using var lost = new CancellationTokenSource();
        var handle = new Mock<IDistributedSynchronizationHandle>();
        handle.SetupGet(item => item.HandleLostToken).Returns(lost.Token);
        var released = false;
        handle.Setup(item => item.DisposeAsync()).Callback(() => released = true).Returns(ValueTask.CompletedTask);
        var distributedLock = new Mock<IDistributedLock>();
        distributedLock.Setup(item => item.AcquireAsync(It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<IDistributedSynchronizationHandle>(handle.Object));
        var provider = new Mock<IDistributedLockProvider>();
        provider.Setup(item => item.CreateLock(It.IsAny<string>())).Returns(distributedLock.Object);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new CacheService(new RecordingDistributedCache(), provider.Object)
            .ExecuteWithLockAsync("index", _ => { lost.Cancel(); return Task.CompletedTask; }, TimeSpan.FromSeconds(5)));

        Assert.True(released);
    }

    private static ICacheService CreateCache(IDistributedCache distributed)
    {
        var provider = new Mock<IDistributedLockProvider>();
        return new CacheService(distributed, provider.Object);
    }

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
