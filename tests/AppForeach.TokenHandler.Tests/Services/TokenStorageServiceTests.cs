using AppForeach.TokenHandler.Services;
using AppForeach.TokenHandler.Extensions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Moq;

namespace AppForeach.TokenHandler.Tests.Services;

public class TokenStorageServiceTests
{
    [Fact]
    public async Task StoreAsync_WithoutSessionId_StoresAndIndexesTheGeneratedSession()
    {
        var storage = new TokenStorageService(new CacheService(new TestHybridCache(), new TestDistributedCache()));
        var tokens = new OpenIdConnectMessage { AccessToken = "access-token" };

        var sessionId = await storage.StoreAsync(tokens);

        Assert.True(Guid.TryParse(sessionId, out _));
        Assert.Equal("access-token", (await storage.GetAsync(sessionId))?.AccessToken);
        Assert.Equal(new[] { sessionId }, await storage.GetSessionIdsAsync());
    }

    [Fact]
    public async Task StoreAsync_AddsSessionToCacheAndIndex()
    {
        var cache = new TestHybridCache();
        var distributedCache = new TestDistributedCache();
        var store = new TokenStorageService(new CacheService(cache, distributedCache));
        var tokenResponse = new OpenIdConnectMessage
        {
            AccessToken = "access-token",
            RefreshToken = "refresh-token"
        };

        await store.StoreAsync("session-1", tokenResponse);

        var storedToken = await store.GetAsync("session-1");
        var sessionIds = await store.GetSessionIdsAsync();

        Assert.NotNull(storedToken);
        Assert.Equal("access-token", storedToken.AccessToken);
        Assert.Contains("session-1", sessionIds);
    }

    [Fact]
    public async Task StoreAsync_KeepsTokensUntilAfterAccessTokenExpiryAndResetsLifetimeOnRefresh()
    {
        var cache = new TestHybridCache();
        var store = new TokenStorageService(new CacheService(cache, new TestDistributedCache()));
        var jwtHandler = new JwtSecurityTokenHandler();
        var initial = new OpenIdConnectMessage
        {
            AccessToken = jwtHandler.WriteToken(new JwtSecurityToken(expires: DateTime.UtcNow.AddMinutes(10))),
            RefreshToken = "refresh-token"
        };

        await store.StoreAsync("session-1", initial);

        Assert.InRange(cache.LastOptions!.Expiration!.Value, TimeSpan.FromMinutes(14.9), TimeSpan.FromMinutes(15));

        var refreshed = new OpenIdConnectMessage
        {
            AccessToken = jwtHandler.WriteToken(new JwtSecurityToken(expires: DateTime.UtcNow.AddMinutes(20))),
            RefreshToken = "new-refresh-token"
        };
        await store.StoreAsync("session-1", refreshed);

        Assert.InRange(cache.LastOptions!.Expiration!.Value, TimeSpan.FromMinutes(24.9), TimeSpan.FromMinutes(25));
        Assert.Equal(refreshed.AccessToken, (await store.GetAsync("session-1"))?.AccessToken);
    }

    [Theory]
    [InlineData("600", 15)]
    [InlineData("0", 5)]
    [InlineData("invalid", 5)]
    [InlineData(null, 5)]
    public async Task StoreAsync_UsesTokenResponseLifetimeWhenJwtExpiryIsUnavailable(string? expiresIn, int expectedMinutes)
    {
        var cache = new TestHybridCache();
        var store = new TokenStorageService(new CacheService(cache, new TestDistributedCache()));
        var token = new OpenIdConnectMessage { AccessToken = "opaque-token", ExpiresIn = expiresIn };

        await store.StoreAsync("session-1", token);

        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), cache.LastOptions?.Expiration);
    }

    [Fact]
    public async Task StoreAsync_RealHybridCacheWritesTheTokenLifetimeToDistributedCache()
    {
        var distributed = new Mock<IDistributedCache>();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(distributed.Object);
        services.AddHybridCache();
        using var provider = services.BuildServiceProvider();
        var store = new TokenStorageService(new CacheService(provider.GetRequiredService<HybridCache>(), distributed.Object));

        await store.StoreAsync("session-1", new OpenIdConnectMessage { AccessToken = "opaque-token", ExpiresIn = "600" });

        distributed.Verify(cache => cache.SetAsync("session-1", It.IsAny<byte[]>(),
            It.Is<DistributedCacheEntryOptions>(options => options.AbsoluteExpirationRelativeToNow == TimeSpan.FromMinutes(15)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RemoveAsync_RemovesSessionFromCacheAndIndex()
    {
        var cache = new TestHybridCache();
        var distributedCache = new TestDistributedCache();
        var store = new TokenStorageService(new CacheService(cache, distributedCache));
        await store.StoreAsync("session-1", new OpenIdConnectMessage { AccessToken = "access-token" });

        await store.RemoveAsync("session-1");

        var storedToken = await store.GetAsync("session-1");
        var sessionIds = await store.GetSessionIdsAsync();

        Assert.Null(storedToken);
        Assert.DoesNotContain("session-1", sessionIds);
    }

    [Fact]
    public async Task ExistingTokenAndIndexKeysRemainReadableAfterStorageSplit()
    {
        const string sessionId = "legacy-session";
        var hybridCache = new TestHybridCache();
        var distributedCache = new TestDistributedCache();
        await hybridCache.SetAsync(sessionId, new OpenIdConnectMessage { AccessToken = "legacy-access" });
        distributedCache.Set("token-handler:sessions", System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new[] { sessionId }, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)), new DistributedCacheEntryOptions());
        var storage = new TokenStorageService(new CacheService(hybridCache, distributedCache));

        Assert.Equal("legacy-access", (await storage.GetAsync(sessionId))?.AccessToken);
        Assert.Equal(new[] { sessionId }, await storage.GetSessionIdsAsync());
    }

    [Fact]
    public async Task ExistingTokenAndProtectedTicketRecordsRemainReadableAndHonorExpiration()
    {
        const string sessionId = "legacy-session";
        var hybridCache = new TestHybridCache();
        var distributedCache = new TestDistributedCache();
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(10);
        var provider = new EphemeralDataProtectionProvider();
        var ticket = new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(SessionExtensions.SessionIdClaimType, sessionId)], "Cookies")),
            new AuthenticationProperties { ExpiresUtc = expiresAt },
            "Cookies");
        var protectedBytes = provider.CreateProtector("AppForeach.TokenHandler.SessionStore.v1")
            .CreateProtector(sessionId)
            .Protect(TicketSerializer.Default.Serialize(ticket));

        await hybridCache.SetAsync(sessionId, new OpenIdConnectMessage { AccessToken = "legacy-access" });
        distributedCache.Set("token-handler:sessions", System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new[] { sessionId }, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)), new DistributedCacheEntryOptions());
        distributedCache.Set("token-handler:ticket:" + sessionId, protectedBytes, new DistributedCacheEntryOptions { AbsoluteExpiration = expiresAt });
        var cache = new CacheService(hybridCache, distributedCache);
        var store = new SessionStore(new TicketStorageService(cache), Mock.Of<ISessionService>(), provider);

        Assert.Equal("legacy-access", (await new TokenStorageService(cache).GetAsync(sessionId))?.AccessToken);
        Assert.Equal(sessionId, (await store.RetrieveAsync(sessionId))?.Principal.FindFirst(SessionExtensions.SessionIdClaimType)?.Value);

        distributedCache.Set("token-handler:ticket:" + sessionId, protectedBytes, new DistributedCacheEntryOptions { AbsoluteExpiration = DateTimeOffset.UtcNow.AddMinutes(-1) });
        Assert.Null(await store.RetrieveAsync(sessionId));
    }

    [Fact]
    public async Task TicketOperations_UseTheExistingCacheKey()
    {
        const string ticketKey = "token-handler:ticket:session-1";
        var distributedCache = new TestDistributedCache();
        var cache = new CacheService(new TestHybridCache(), distributedCache);
        var store = new TicketStorageService(cache);
        var payload = new byte[] { 1, 2, 3, 4 };
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(10);
        await store.StoreAsync("session-1", payload, expiresAt);

        Assert.Equal(payload, distributedCache.Get(ticketKey));
        Assert.Equal(expiresAt, distributedCache.LastOptions?.AbsoluteExpiration);
        var existingPayload = new byte[] { 5, 6, 7 };
        distributedCache.Set(ticketKey, existingPayload, new DistributedCacheEntryOptions());
        Assert.Equal(existingPayload, await store.GetAsync("session-1"));
        await store.RemoveAsync("session-1");
        Assert.Null(distributedCache.Get(ticketKey));
    }

    private sealed class TestDistributedCache : IDistributedCache
    {
        private readonly Dictionary<string, byte[]> _values = new(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTimeOffset?> _expirations = new(StringComparer.Ordinal);
        public DistributedCacheEntryOptions? LastOptions { get; private set; }

        public byte[]? Get(string key)
        {
            if (_expirations.TryGetValue(key, out var expiresAt) && expiresAt <= DateTimeOffset.UtcNow)
            {
                Remove(key);
                return null;
            }
            return _values.TryGetValue(key, out var value) ? value : null;
        }

        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) =>
            Task.FromResult(Get(key));

        public void Refresh(string key)
        {
        }

        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;

        public void Remove(string key)
        {
            _values.Remove(key);
            _expirations.Remove(key);
        }

        public Task RemoveAsync(string key, CancellationToken token = default)
        {
            Remove(key);
            return Task.CompletedTask;
        }

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options)
        {
            LastOptions = options;
            _values[key] = value;
            _expirations[key] = options.AbsoluteExpiration;
        }

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
        {
            Set(key, value, options);
            return Task.CompletedTask;
        }
    }

    private sealed class TestHybridCache : HybridCache
    {
        private readonly Dictionary<string, object> _values = new(StringComparer.Ordinal);
        public HybridCacheEntryOptions? LastOptions { get; private set; }

        public override ValueTask<T> GetOrCreateAsync<TState, T>(
            string key,
            TState state,
            Func<TState, CancellationToken, ValueTask<T>> factory,
            HybridCacheEntryOptions? options = null,
            IEnumerable<string>? tags = null,
            CancellationToken cancellationToken = default)
        {
            if (_values.TryGetValue(key, out var value))
            {
                return ValueTask.FromResult((T)value);
            }

            return factory(state, cancellationToken);
        }

        public override ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default)
        {
            _values.Remove(key);
            return ValueTask.CompletedTask;
        }

        public override ValueTask RemoveByTagAsync(string tag, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public override ValueTask SetAsync<T>(string key, T value, HybridCacheEntryOptions? options = null, IEnumerable<string>? tags = null, CancellationToken cancellationToken = default)
        {
            LastOptions = options;
            _values[key] = value!;
            return ValueTask.CompletedTask;
        }
    }
}
