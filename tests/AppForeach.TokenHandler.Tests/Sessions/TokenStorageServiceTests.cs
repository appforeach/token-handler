using AppForeach.TokenHandler.Caching;
using AppForeach.TokenHandler.Configuration;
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

        Guid.TryParse(id, out _).ShouldBeTrue();
        var actual = await store.GetAsync(id);
        (actual?.AccessToken).ShouldBe(response.AccessToken);
        (actual?.RefreshToken).ShouldBe(response.RefreshToken);
        (actual?.IdToken).ShouldBe(response.IdToken);
        (await store.GetSessionIdsAsync()).ShouldContain(id);
        distributed.Get("token-handler:token:" + id).ShouldNotBeNull();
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
        DateTimeOffset.Parse(deadline!).ShouldBe(now.AddHours(8));

        await store.StoreAsync(id, new OpenIdConnectMessage { AccessToken = "next", RefreshToken = "next-refresh" });
        var updated = await store.GetAsync(id);
        updated!.GetParameter(SessionLifecycle.ExpirationParameter).ShouldBe(deadline);
        updated.RefreshToken.ShouldBe("next-refresh");
        distributed.GetOptions("token-handler:token:" + id)!.AbsoluteExpirationRelativeToNow.ShouldBeNull();
        distributed.GetOptions("token-handler:token:" + id)!.AbsoluteExpiration.ShouldBeNull();
    }

    [Fact]
    public async Task StoreAsync_UsesSuppliedIdAndResetsLifetimeOnRefresh()
    {
        var distributed = new TestDistributedCache();
        var store = CreateStore(distributed);
        var jwt = new JwtSecurityTokenHandler();
        var token = new OpenIdConnectMessage { AccessToken = jwt.WriteToken(new JwtSecurityToken(expires: DateTime.UtcNow.AddMinutes(10))) };

        await store.StoreAsync("provided", token);
        distributed.GetOptions("token-handler:token:provided")!.AbsoluteExpirationRelativeToNow!.Value.ShouldBeInRange(TimeSpan.FromMinutes(14.9), TimeSpan.FromMinutes(15));

        var refreshed = new OpenIdConnectMessage { AccessToken = jwt.WriteToken(new JwtSecurityToken(expires: DateTime.UtcNow.AddMinutes(20))) };
        await store.StoreAsync("provided", refreshed);
        distributed.GetOptions("token-handler:token:provided")!.AbsoluteExpirationRelativeToNow!.Value.ShouldBeInRange(TimeSpan.FromMinutes(24.9), TimeSpan.FromMinutes(25));
        ((await store.GetAsync("provided"))?.AccessToken).ShouldBe(refreshed.AccessToken);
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

        (distributed.GetOptions("token-handler:token:session")?.AbsoluteExpirationRelativeToNow).ShouldBe(TimeSpan.FromMinutes(expectedMinutes));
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

        (distributed.GetOptions("token-handler:token:session")?.AbsoluteExpirationRelativeToNow).ShouldBe(TimeSpan.FromMinutes(expectedMinutes));
        ((await store.GetAsync("session"))?.AccessToken).ShouldBe(accessToken);
    }

    [Fact]
    public async Task GetSessionIdsAsync_WithNullSerializedIndex_ReturnsEmptyAndAllowsNewSession()
    {
        var distributed = new TestDistributedCache();
        distributed.Set(TokenStorageService.SessionIndexCacheKey, "null"u8.ToArray(), new DistributedCacheEntryOptions());
        var store = CreateStore(distributed);

        (await store.GetSessionIdsAsync()).ShouldBeEmpty();
        await store.StoreAsync("session", new OpenIdConnectMessage { AccessToken = "access" });

        (await store.GetSessionIdsAsync()).ShouldBe(new[] { "session" });
    }

    [Fact]
    public async Task RemoveAsync_RemovesTokenAndIndexEntry()
    {
        var store = CreateStore(new TestDistributedCache());
        await store.StoreAsync("remove-me", new OpenIdConnectMessage { AccessToken = "access" });

        await store.RemoveAsync("remove-me");

        (await store.GetAsync("remove-me")).ShouldBeNull();
        (await store.GetSessionIdsAsync()).ShouldNotContain("remove-me");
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

        (await ticketStorage.GetAsync(sessionId)).ShouldBe(payload);
        (distributed.LastOptions?.AbsoluteExpiration).ShouldBe(expiry);
        await ticketStorage.RemoveAsync(sessionId);
        (await ticketStorage.GetAsync(sessionId)).ShouldBeNull();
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
        var tokenStorage = new Mock<ITokenStorageService>();
        tokenStorage.Setup(storage => storage.GetAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OpenIdConnectMessage { AccessToken = "access-token" });
        var store = new SessionStore(new TicketStorageService(cache), Mock.Of<ISessionService>(), protection, TestLockProvider.CreateSessionLocks(), Microsoft.Extensions.Logging.Abstractions.NullLogger<SessionStore>.Instance, tokenStorage.Object);

        await store.StoreAsync(ticket);
        ((await store.RetrieveAsync(sessionId))?.Principal.FindFirst(SessionExtensions.SessionIdClaimType)?.Value).ShouldBe(sessionId);
        distributed.Set("token-handler:ticket:" + sessionId, [1], new DistributedCacheEntryOptions { AbsoluteExpiration = DateTimeOffset.UtcNow.AddMinutes(-1) });
        (await store.RetrieveAsync(sessionId)).ShouldBeNull();
    }

    private static TokenStorageService CreateStore(IDistributedCache distributed, IOptions<TokenHandlerOptions>? options = null,
        IDateTimeProvider? clock = null)
    {
        var cache = CreateCache(distributed);
        return new TokenStorageService(cache, TestLockProvider.CreateSessionLocks(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TokenStorageService>.Instance,
            options ?? Microsoft.Extensions.Options.Options.Create(new TokenHandlerOptions()),
            clock ?? new DateTimeProvider());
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
