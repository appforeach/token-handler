using AppForeach.TokenHandler.Caching;
using AppForeach.TokenHandler.Configuration.Options;
using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Sessions.Extensions;
using AppForeach.TokenHandler.Tokens;
using AppForeach.TokenHandler.Tests.Common;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Options;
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
        var store = CreateStore(distributed);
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
    public async Task StoreAsync_PreservesAbsoluteDeadlineAndKeepsTokenAvailableUntilRemoval()
    {
        var distributed = new TestDistributedCache();
        var now = DateTimeOffset.UtcNow;
        var clock = Mock.Of<IDateTimeProvider>(provider => provider.GetUtcNow() == now);
        var options = new TokenHandlerOptions();
        options.RefreshTokenOptions.AbsoluteExpirationInMinutes = TimeSpan.FromHours(8);
        var store = CreateStore(distributed, Microsoft.Extensions.Options.Options.Create(options), clock);

        var id = await store.StoreAsync(new OpenIdConnectMessage { AccessToken = "first", RefreshToken = "first-refresh" });
        var deadline = (await store.GetAsync(id))!.GetParameter(SessionLifecycle.ExpirationParameter);
        Assert.Equal(now.AddHours(8), DateTimeOffset.Parse(deadline!));

        await store.StoreAsync(id, new OpenIdConnectMessage { AccessToken = "next", RefreshToken = "next-refresh" });
        var updated = await store.GetAsync(id);
        Assert.Equal(deadline, updated!.GetParameter(SessionLifecycle.ExpirationParameter));
        Assert.Equal("next-refresh", updated.RefreshToken);
        Assert.Null(distributed.GetOptions("token-handler:token:" + id)!.AbsoluteExpirationRelativeToNow);
        Assert.Null(distributed.GetOptions("token-handler:token:" + id)!.AbsoluteExpiration);
    }

    [Fact]
    public async Task StoreAsync_UsesSuppliedIdAndResetsLifetimeOnRefresh()
    {
        var distributed = new TestDistributedCache();
        var store = CreateStore(distributed);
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
        var store = CreateStore(distributed);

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
        var store = CreateStore(distributed);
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
        var store = CreateStore(distributed);

        Assert.Empty(await store.GetSessionIdsAsync());
        await store.StoreAsync("session", new OpenIdConnectMessage { AccessToken = "access" });

        Assert.Equal(new[] { "session" }, await store.GetSessionIdsAsync());
    }

    [Fact]
    public async Task RemoveAsync_RemovesTokenAndIndexEntry()
    {
        var store = CreateStore(new TestDistributedCache());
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
        var cache = CreateCache(distributed);
        var store = new SessionStore(new TicketStorageService(cache), Mock.Of<ISessionService>(), protection, TestLockProvider.CreateSessionLocks());

        await store.StoreAsync(ticket);
        Assert.Equal(sessionId, (await store.RetrieveAsync(sessionId))?.Principal.FindFirst(SessionExtensions.SessionIdClaimType)?.Value);
        distributed.Set("token-handler:ticket:" + sessionId, [1], new DistributedCacheEntryOptions { AbsoluteExpiration = DateTimeOffset.UtcNow.AddMinutes(-1) });
        Assert.Null(await store.RetrieveAsync(sessionId));
    }

    private static TokenStorageService CreateStore(IDistributedCache distributed, IOptions<TokenHandlerOptions>? options = null,
        IDateTimeProvider? clock = null)
    {
        var cache = CreateCache(distributed);
        return new TokenStorageService(cache, TestLockProvider.CreateSessionLocks(), options, clock);
    }

    private static ICacheService CreateCache(IDistributedCache distributed) => new CacheService(distributed);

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
