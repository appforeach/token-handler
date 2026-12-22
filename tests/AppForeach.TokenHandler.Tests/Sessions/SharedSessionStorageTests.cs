using AppForeach.TokenHandler.Caching;
using AppForeach.TokenHandler.Configuration.Extensions;
using AppForeach.TokenHandler.Sessions;
using Medallion.Threading;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Moq;
using System.Collections.Concurrent;

namespace AppForeach.TokenHandler.Tests.Sessions;

public sealed class SharedSessionStorageTests
{
    [Fact]
    public async Task IndependentProvidersShareTokenTicketRefreshWorkerLookupAndLogout()
    {
        var backing = new SharedStorage();
        using var bff = CreateProvider(backing);
        using var worker = CreateProvider(backing);
        var bffTokens = bff.GetRequiredService<ITokenStorageService>();
        var workerTokens = worker.GetRequiredService<ITokenStorageService>();
        var bffTickets = bff.GetRequiredService<ITicketStorageService>();
        var workerTickets = worker.GetRequiredService<ITicketStorageService>();
        var sessionId = "test-" + Guid.NewGuid().ToString("N");

        await bffTokens.StoreAsync(sessionId, new OpenIdConnectMessage { AccessToken = "first-access", RefreshToken = "refresh" });
        await bffTickets.StoreAsync(sessionId, [1, 2, 3], DateTimeOffset.UtcNow.AddMinutes(10));
        Assert.Equal("first-access", (await workerTokens.GetAsync(sessionId))?.AccessToken);
        Assert.Equal([1, 2, 3], await workerTickets.GetAsync(sessionId));
        Assert.Contains(sessionId, await workerTokens.GetSessionIdsAsync());

        await workerTokens.StoreAsync(sessionId, new OpenIdConnectMessage { AccessToken = "refreshed-access", RefreshToken = "new-refresh" });
        await workerTickets.StoreAsync(sessionId, [4, 5, 6], DateTimeOffset.UtcNow.AddMinutes(20));
        Assert.Equal("refreshed-access", (await bffTokens.GetAsync(sessionId))?.AccessToken);
        Assert.Equal([4, 5, 6], await bffTickets.GetAsync(sessionId));

        await worker.GetRequiredService<ISessionService>().RemoveAsync(sessionId);
        Assert.Null(await bffTokens.GetAsync(sessionId));
        Assert.Null(await bffTickets.GetAsync(sessionId));
        Assert.DoesNotContain(sessionId, await bffTokens.GetSessionIdsAsync());
    }

    [Fact]
    public async Task ConcurrentProvidersKeepSessionIndexAdditionsAndRemovals()
    {
        var backing = new SharedStorage();
        using var first = CreateProvider(backing);
        using var second = CreateProvider(backing);
        var firstTokens = first.GetRequiredService<ITokenStorageService>();
        var secondTokens = second.GetRequiredService<ITokenStorageService>();
        var existing = Enumerable.Range(0, 20).Select(_ => "old-" + Guid.NewGuid().ToString("N")).ToArray();
        foreach (var id in existing)
        {
            await firstTokens.StoreAsync(id, new OpenIdConnectMessage { AccessToken = "old" });
        }

        var added = Enumerable.Range(0, 20).Select(_ => "new-" + Guid.NewGuid().ToString("N")).ToArray();
        await Task.WhenAll(
            added.Select((id, index) => (index % 2 == 0 ? firstTokens : secondTokens)
                .StoreAsync(id, new OpenIdConnectMessage { AccessToken = "new" }))
                .Concat(existing.Select((id, index) => (index % 2 == 0 ? secondTokens : firstTokens).RemoveAsync(id))));

        var index = await firstTokens.GetSessionIdsAsync();
        Assert.All(added, id => Assert.Contains(id, index));
        Assert.All(existing, id => Assert.DoesNotContain(id, index));
        await Task.WhenAll(added.Select(id => firstTokens.RemoveAsync(id)));
    }

    [Fact]
    public async Task SharedLockProviderSupportsContentionCancellationAndReleaseAfterFailure()
    {
        var backing = new SharedStorage();
        using var first = CreateProvider(backing);
        using var second = CreateProvider(backing);
        var lockProvider = first.GetRequiredService<IDistributedLockProvider>();
        var secondCache = second.GetRequiredService<ICacheService>();
        var key = "test-lock-" + Guid.NewGuid().ToString("N");
        var held = await lockProvider.CreateLock("TokenHandler_" + key + ":lock").AcquireAsync(TimeSpan.FromSeconds(5));
        try
        {
            await Assert.ThrowsAsync<TimeoutException>(() => secondCache.ExecuteWithLockAsync(key, _ => Task.CompletedTask, TimeSpan.FromMilliseconds(100)));
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => secondCache.ExecuteWithLockAsync(key, _ => Task.CompletedTask, TimeSpan.FromSeconds(5), cancellation.Token));
        }
        finally
        {
            await held.DisposeAsync();
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => secondCache.ExecuteWithLockAsync(key, _ => throw new InvalidOperationException("callback failed"), TimeSpan.FromSeconds(2)));
        await secondCache.ExecuteWithLockAsync(key, _ => Task.CompletedTask, TimeSpan.FromSeconds(2));
    }

    private static ServiceProvider CreateProvider(SharedStorage backing)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IDistributedLockProvider>(backing.Locks);
        services.AddExpiringTokensRefreshInfrastructure(options =>
        {
            options.CacheOptions.RedisConnectionString = "unused-in-test";
            options.ConfigureOidcOptions = oidc =>
            {
                oidc.Authority = "https://identity.example/realm";
                oidc.ClientId = "integration-test";
                oidc.ClientSecret = "integration-secret";
            };
        });
        // The production Redis registration is replaced with one shared in-process backend for these tests.
        services.AddSingleton<IDistributedCache>(backing.Cache);
        return services.BuildServiceProvider();
    }

    private sealed class SharedStorage
    {
        public SharedDistributedCache Cache { get; } = new();
        public SharedLockProvider Locks { get; } = new();
    }

    private sealed class SharedDistributedCache : IDistributedCache
    {
        private sealed record Entry(byte[] Value, DateTimeOffset? ExpiresAt);
        private readonly ConcurrentDictionary<string, Entry> _values = new(StringComparer.Ordinal);

        public byte[]? Get(string key)
        {
            if (!_values.TryGetValue(key, out var entry)) return null;
            if (entry.ExpiresAt <= DateTimeOffset.UtcNow) { _values.TryRemove(key, out _); return null; }
            return entry.Value.ToArray();
        }
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) { token.ThrowIfCancellationRequested(); return Task.FromResult(Get(key)); }
        public void Refresh(string key) { }
        public Task RefreshAsync(string key, CancellationToken token = default) { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
        public void Remove(string key) => _values.TryRemove(key, out _);
        public Task RemoveAsync(string key, CancellationToken token = default) { token.ThrowIfCancellationRequested(); Remove(key); return Task.CompletedTask; }
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => _values[key] = new Entry(
            value.ToArray(), options.AbsoluteExpiration ?? (options.AbsoluteExpirationRelativeToNow is { } relative ? DateTimeOffset.UtcNow + relative : null));
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) { token.ThrowIfCancellationRequested(); Set(key, value, options); return Task.CompletedTask; }
    }

    private sealed class SharedLockProvider : IDistributedLockProvider
    {
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _semaphores = new(StringComparer.Ordinal);

        public IDistributedLock CreateLock(string name)
        {
            var semaphore = _semaphores.GetOrAdd(name, _ => new SemaphoreSlim(1, 1));
            var distributedLock = new Mock<IDistributedLock>();
            distributedLock.SetupGet(item => item.Name).Returns(name);
            distributedLock.Setup(item => item.AcquireAsync(It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
                .Returns(async (TimeSpan? timeout, CancellationToken cancellationToken) =>
                {
                    var acquired = timeout is { } wait
                        ? await semaphore.WaitAsync(wait, cancellationToken)
                        : await WaitIndefinitelyAsync(semaphore, cancellationToken);
                    if (!acquired) throw new TimeoutException("Timed out waiting for the in-process test lock.");
                    var handle = new Mock<IDistributedSynchronizationHandle>();
                    handle.SetupGet(item => item.HandleLostToken).Returns(CancellationToken.None);
                    var released = 0;
                    handle.Setup(item => item.DisposeAsync()).Callback(() =>
                    {
                        if (Interlocked.Exchange(ref released, 1) == 0) semaphore.Release();
                    }).Returns(ValueTask.CompletedTask);
                    return handle.Object;
                });
            return distributedLock.Object;
        }

        private static async Task<bool> WaitIndefinitelyAsync(SemaphoreSlim semaphore, CancellationToken cancellationToken)
        {
            await semaphore.WaitAsync(cancellationToken);
            return true;
        }
    }
}
