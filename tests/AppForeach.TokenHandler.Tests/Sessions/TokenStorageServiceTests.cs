using AppForeach.TokenHandler.Caching;
using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Sessions.Extensions;
using Medallion.Threading;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Moq;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.Json;

namespace AppForeach.TokenHandler.Tests.Sessions;

public class TokenStorageServiceTests
{
    [Fact]
    public async Task StoreAsync_GeneratesSessionIdAndRoundTripsTokenParameters()
    {
        var distributed = new TestDistributedCache();
        var store = new TokenStorageService(CreateCache(distributed));
        var response = new OpenIdConnectMessage { AccessToken = "access", RefreshToken = "refresh", IdToken = "id", ExpiresIn = "600" };

        var id = await store.StoreAsync(response);

        Assert.True(Guid.TryParse(id, out _));
        var actual = await store.GetAsync(id);
        Assert.Equal(response.AccessToken, actual?.AccessToken);
        Assert.Equal(response.RefreshToken, actual?.RefreshToken);
        Assert.Equal(response.IdToken, actual?.IdToken);
        Assert.Contains(id, await store.GetSessionIdsAsync());
        Assert.NotNull(distributed.Get("token-handler:token:" + id));
    }

    [Fact]
    public async Task StoreAsync_UsesSuppliedIdAndResetsLifetimeOnRefresh()
    {
        var distributed = new TestDistributedCache();
        var store = new TokenStorageService(CreateCache(distributed));
        var jwt = new JwtSecurityTokenHandler();
        var token = new OpenIdConnectMessage { AccessToken = jwt.WriteToken(new JwtSecurityToken(expires: DateTime.UtcNow.AddMinutes(10))) };

        await store.StoreAsync("provided", token);
        Assert.InRange(distributed.GetOptions("token-handler:token:provided")!.AbsoluteExpirationRelativeToNow!.Value, TimeSpan.FromMinutes(14.9), TimeSpan.FromMinutes(15));

        var refreshed = new OpenIdConnectMessage { AccessToken = jwt.WriteToken(new JwtSecurityToken(expires: DateTime.UtcNow.AddMinutes(20))) };
        await store.StoreAsync("provided", refreshed);
        Assert.InRange(distributed.GetOptions("token-handler:token:provided")!.AbsoluteExpirationRelativeToNow!.Value, TimeSpan.FromMinutes(24.9), TimeSpan.FromMinutes(25));
        Assert.Equal(refreshed.AccessToken, (await store.GetAsync("provided"))?.AccessToken);
    }

    [Theory]
    [InlineData("600", 15)]
    [InlineData("0", 5)]
    [InlineData("invalid", 5)]
    [InlineData(null, 5)]
    public async Task StoreAsync_UsesResponseLifetimeOrRefreshFallback(string? expiresIn, int expectedMinutes)
    {
        var distributed = new TestDistributedCache();
        var store = new TokenStorageService(CreateCache(distributed));

        await store.StoreAsync("session", new OpenIdConnectMessage { AccessToken = "opaque", ExpiresIn = expiresIn });

        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), distributed.GetOptions("token-handler:token:session")?.AbsoluteExpirationRelativeToNow);
    }

    [Theory]
    [InlineData("expired", 5)]
    [InlineData("no-expiration", 15)]
    [InlineData("malformed", 15)]
    public async Task StoreAsync_HandlesJwtExpirationEdgeCases(string tokenKind, int expectedMinutes)
    {
        var distributed = new TestDistributedCache();
        var store = new TokenStorageService(CreateCache(distributed));
        var jwt = new JwtSecurityTokenHandler();
        var accessToken = tokenKind switch
        {
            "expired" => jwt.WriteToken(new JwtSecurityToken(expires: DateTime.UtcNow.AddMinutes(-10))),
            "no-expiration" => jwt.WriteToken(new JwtSecurityToken()),
            _ => "e30.bm90LWpzb24."
        };

        await store.StoreAsync("session", new OpenIdConnectMessage { AccessToken = accessToken, ExpiresIn = "600" });

        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), distributed.GetOptions("token-handler:token:session")?.AbsoluteExpirationRelativeToNow);
        Assert.Equal(accessToken, (await store.GetAsync("session"))?.AccessToken);
    }

    [Fact]
    public async Task GetSessionIdsAsync_WithNullSerializedIndex_ReturnsEmptyAndAllowsNewSession()
    {
        var distributed = new TestDistributedCache();
        distributed.Set(TokenStorageService.SessionIndexCacheKey, "null"u8.ToArray(), new DistributedCacheEntryOptions());
        var store = new TokenStorageService(CreateCache(distributed));

        Assert.Empty(await store.GetSessionIdsAsync());
        await store.StoreAsync("session", new OpenIdConnectMessage { AccessToken = "access" });

        Assert.Equal(new[] { "session" }, await store.GetSessionIdsAsync());
    }

    [Fact]
    public async Task RemoveAsync_RemovesTokenAndIndexEntry()
    {
        var store = new TokenStorageService(CreateCache(new TestDistributedCache()));
        await store.StoreAsync("remove-me", new OpenIdConnectMessage { AccessToken = "access" });

        await store.RemoveAsync("remove-me");

        Assert.Null(await store.GetAsync("remove-me"));
        Assert.DoesNotContain("remove-me", await store.GetSessionIdsAsync());
    }

    [Fact]
    public async Task TicketStorage_PreservesProtectedBytesAndAbsoluteExpiration()
    {
        const string sessionId = "session";
        var distributed = new TestDistributedCache();
        var ticketStorage = new TicketStorageService(CreateCache(distributed));
        var payload = new byte[] { 1, 2, 3 };
        var expiry = DateTimeOffset.UtcNow.AddMinutes(10);

        await ticketStorage.StoreAsync(sessionId, payload, expiry);

        Assert.Equal(payload, await ticketStorage.GetAsync(sessionId));
        Assert.Equal(expiry, distributed.LastOptions?.AbsoluteExpiration);
        await ticketStorage.RemoveAsync(sessionId);
        Assert.Null(await ticketStorage.GetAsync(sessionId));
    }

    [Fact]
    public async Task SessionStore_RestoresTicketAndHonorsTicketExpiration()
    {
        const string sessionId = "session";
        var distributed = new TestDistributedCache();
        var protection = new EphemeralDataProtectionProvider();
        var expiry = DateTimeOffset.UtcNow.AddMinutes(10);
        var ticket = new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(SessionExtensions.SessionIdClaimType, sessionId)], "Cookies")),
            new AuthenticationProperties { ExpiresUtc = expiry }, "Cookies");
        var store = new SessionStore(new TicketStorageService(CreateCache(distributed)), Mock.Of<ISessionService>(), protection);

        await store.StoreAsync(ticket);
        Assert.Equal(sessionId, (await store.RetrieveAsync(sessionId))?.Principal.FindFirst(SessionExtensions.SessionIdClaimType)?.Value);
        distributed.Set("token-handler:ticket:" + sessionId, [1], new DistributedCacheEntryOptions { AbsoluteExpiration = DateTimeOffset.UtcNow.AddMinutes(-1) });
        Assert.Null(await store.RetrieveAsync(sessionId));
    }

    private static ICacheService CreateCache(IDistributedCache distributed)
    {
        var handle = new Mock<IDistributedSynchronizationHandle>();
        handle.SetupGet(item => item.HandleLostToken).Returns(CancellationToken.None);
        var distributedLock = new Mock<IDistributedLock>();
        distributedLock.Setup(item => item.AcquireAsync(It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .Returns((TimeSpan? _, CancellationToken _) => new ValueTask<IDistributedSynchronizationHandle>(handle.Object));
        var provider = new Mock<IDistributedLockProvider>();
        provider.Setup(item => item.CreateLock(It.IsAny<string>())).Returns(distributedLock.Object);
        return new CacheService(distributed, provider.Object);
    }

    private sealed class TestDistributedCache : IDistributedCache
    {
        private readonly Dictionary<string, byte[]> _values = new(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTimeOffset?> _expirations = new(StringComparer.Ordinal);
        private readonly Dictionary<string, DistributedCacheEntryOptions> _options = new(StringComparer.Ordinal);
        public DistributedCacheEntryOptions? LastOptions { get; private set; }
        public DistributedCacheEntryOptions? GetOptions(string key) => _options.GetValueOrDefault(key);
        public byte[]? Get(string key)
        {
            if (_expirations.TryGetValue(key, out var expiresAt) && expiresAt <= DateTimeOffset.UtcNow) { Remove(key); return null; }
            return _values.GetValueOrDefault(key);
        }
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Task.FromResult(Get(key));
        public void Refresh(string key) { }
        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;
        public void Remove(string key) { _values.Remove(key); _expirations.Remove(key); }
        public Task RemoveAsync(string key, CancellationToken token = default) { Remove(key); return Task.CompletedTask; }
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options)
        {
            LastOptions = options;
            _options[key] = options;
            _values[key] = value;
            _expirations[key] = options.AbsoluteExpiration ?? (options.AbsoluteExpirationRelativeToNow is { } relative ? DateTimeOffset.UtcNow + relative : null);
        }
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) { Set(key, value, options); return Task.CompletedTask; }
    }
}
