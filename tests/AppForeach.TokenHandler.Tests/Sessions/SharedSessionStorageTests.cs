using AppForeach.TokenHandler.Configuration;
using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Sessions.Extensions;
using AppForeach.TokenHandler.Tests.Common;
using AppForeach.TokenHandler.Tokens;
using AppForeach.TokenHandler.Tokens.Refresh;
using Medallion.Threading;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Moq;
using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text.Json;

namespace AppForeach.TokenHandler.Tests.Sessions;

public sealed class SharedSessionStorageTests
{
    [Fact]
    public async Task AbsoluteExpiration_SurvivesRepeatedRefreshesAndIsEnforcedByWorker()
    {
        var backing = new SharedStorage();
        var clock = new MutableClock();
        var revoked = new List<string>();
        var rotations = 0;
        using var client = new HttpClient(new DelegateHandler(async (request, cancellationToken) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/revoke"))
            {
                revoked.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            return RefreshResponse(clock, $"rotation-{++rotations}");
        }));
        using var bff = CreateProvider(backing, TimeSpan.FromHours(8), clock, client);
        using var worker = CreateProvider(backing, TimeSpan.Zero, clock, client);
        var storage = bff.GetRequiredService<ITokenStorageService>();
        var tickets = bff.GetRequiredService<ITicketStorageService>();
        var service = bff.GetRequiredService<ITokenService>();
        var sessionId = await storage.StoreAsync(new OpenIdConnectMessage
        {
            AccessToken = NearExpiryToken(clock),
            RefreshToken = "initial"
        });
        await tickets.StoreAsync(sessionId, [1, 2, 3], null);
        var deadline = (await storage.GetAsync(sessionId))!.GetParameter(SessionLifecycle.ExpirationParameter);
        Assert.NotNull(deadline);

        clock.Advance(TimeSpan.FromHours(3));
        await worker.GetRequiredService<IBackgroundTokenRefreshService>().HandleAsync(CancellationToken.None);
        Assert.NotNull(await service.GetAccessToken(sessionId));
        clock.Advance(TimeSpan.FromHours(4));
        await worker.GetRequiredService<IBackgroundTokenRefreshService>().HandleAsync(CancellationToken.None);
        Assert.Equal(2, rotations);
        Assert.Equal(deadline, (await storage.GetAsync(sessionId))!.GetParameter(SessionLifecycle.ExpirationParameter));
        Assert.Empty(revoked);

        clock.Advance(TimeSpan.FromHours(1));
        await worker.GetRequiredService<IBackgroundTokenRefreshService>().HandleAsync(CancellationToken.None);

        Assert.Equal(2, rotations);
        Assert.Contains("token=rotation-2", Assert.Single(revoked));
        Assert.Null(await service.GetAccessToken(sessionId));
        Assert.Null(await storage.GetAsync(sessionId));
        Assert.Null(await tickets.GetAsync(sessionId));
        Assert.DoesNotContain(sessionId, await storage.GetSessionIdsAsync());

        var lateRenewal = new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(SessionExtensions.SessionIdClaimType, sessionId)], "Cookies")),
            new AuthenticationProperties(), "Cookies");
        var sessionStore = new SessionStore(tickets, bff.GetRequiredService<ISessionService>(),
            new EphemeralDataProtectionProvider(), bff.GetRequiredService<ISessionLockService>(), storage);
        await sessionStore.RenewAsync(sessionId, lateRenewal);
        Assert.Null(await tickets.GetAsync(sessionId));
    }

    [Fact]
    public async Task AbsoluteExpiration_RevokesRotatedTokenWhenRefreshCrossesDeadlineAndCannotResurrectSession()
    {
        var backing = new SharedStorage();
        var clock = new MutableClock();
        var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishRefresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var revoked = new List<string>();
        using var client = new HttpClient(new DelegateHandler(async (request, cancellationToken) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/revoke"))
            {
                revoked.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }

            refreshStarted.TrySetResult();
            await finishRefresh.Task.WaitAsync(cancellationToken);
            return RefreshResponse(clock, "latest");
        }));
        using var bff = CreateProvider(backing, TimeSpan.FromHours(8), clock, client);
        using var worker = CreateProvider(backing, TimeSpan.FromHours(8), clock, client);
        var storage = bff.GetRequiredService<ITokenStorageService>();
        var tickets = bff.GetRequiredService<ITicketStorageService>();
        var service = bff.GetRequiredService<ITokenService>();
        var sessionId = await storage.StoreAsync(new OpenIdConnectMessage
        {
            AccessToken = NearExpiryToken(clock),
            RefreshToken = "initial"
        });
        await tickets.StoreAsync(sessionId, [1], null);
        clock.Advance(TimeSpan.FromHours(7));

        var sweep = worker.GetRequiredService<IBackgroundTokenRefreshService>().HandleAsync(CancellationToken.None);
        await refreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromHours(1));
        var request = service.GetAccessToken(sessionId);
        finishRefresh.TrySetResult();

        Assert.Null(await request);
        await sweep;
        Assert.Contains("token=latest", Assert.Single(revoked));
        Assert.Null(await storage.GetAsync(sessionId));
        Assert.Null(await tickets.GetAsync(sessionId));
        Assert.DoesNotContain(sessionId, await storage.GetSessionIdsAsync());
    }

    [Fact]
    public async Task AbsoluteExpiration_RejectsLegacySessionImmediatelyEvenWithFreshAccessToken()
    {
        var backing = new SharedStorage();
        var clock = new MutableClock();
        var revoked = new List<string>();
        using var client = new HttpClient(new DelegateHandler(async (request, cancellationToken) =>
        {
            Assert.EndsWith("/revoke", request.RequestUri!.AbsolutePath);
            revoked.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        using var oldHost = CreateProvider(backing, TimeSpan.Zero, clock, client);
        using var newHost = CreateProvider(backing, TimeSpan.FromHours(8), clock, client);
        var storage = oldHost.GetRequiredService<ITokenStorageService>();
        var tickets = oldHost.GetRequiredService<ITicketStorageService>();
        var accessToken = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(expires: clock.GetUtcNow().AddHours(1).UtcDateTime));
        var sessionId = await storage.StoreAsync(new OpenIdConnectMessage { AccessToken = accessToken, RefreshToken = "legacy" });
        await tickets.StoreAsync(sessionId, [1], null);

        Assert.Equal(accessToken, await oldHost.GetRequiredService<ITokenService>().GetAccessToken(sessionId));
        Assert.Null(await newHost.GetRequiredService<ITokenService>().GetAccessToken(sessionId));
        Assert.Contains("token=legacy", Assert.Single(revoked));
        Assert.Null(await storage.GetAsync(sessionId));
        Assert.Null(await tickets.GetAsync(sessionId));
        Assert.DoesNotContain(sessionId, await storage.GetSessionIdsAsync());
    }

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
        var firstLocks = first.GetRequiredService<ISessionLockService>();
        var secondLocks = second.GetRequiredService<ISessionLockService>();
        var sessionId = "test-lock-" + Guid.NewGuid().ToString("N");
        await using (var held = await firstLocks.AcquireLockAsync(sessionId))
        {
            await using var independentSession = await secondLocks.AcquireLockAsync("another-session");
            await using var indexLock = await firstLocks.AcquireIndexLockAsync();
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => secondLocks.AcquireLockAsync(sessionId, cancellation.Token));
            using var indexCancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => secondLocks.AcquireIndexLockAsync(indexCancellation.Token));
        }

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var held = await secondLocks.AcquireLockAsync(sessionId);
            throw new InvalidOperationException("protected operation failed");
        });

        await using var reacquired = await firstLocks.AcquireLockAsync(sessionId);
        Assert.False(reacquired.CancellationToken.IsCancellationRequested);
    }

    private static ServiceProvider CreateProvider(SharedStorage backing, TimeSpan absoluteLifetime = default,
        IDateTimeProvider? clock = null, HttpClient? client = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IDistributedLockProvider>(backing.Locks);
        services.AddExpiringTokensRefreshInfrastructure(options =>
        {
            options.RefreshTokenOptions.AbsoluteExpirationInMinutes = absoluteLifetime;
            options.CacheOptions.RedisConnectionString = "unused-in-test";
            options.ConfigureOidcOptions = oidc =>
            {
                oidc.Authority = "https://identity.example/realm";
                oidc.ClientId = "integration-test";
                oidc.ClientSecret = "integration-secret";
            };
        });
        services.AddOptions<OpenIdConnectOptions>("oidc").Configure(options =>
        {
            options.Authority = "https://identity.example/realm";
            options.ClientId = "integration-test";
            options.ClientSecret = "integration-secret";
        });
        if (clock is not null)
            services.AddSingleton(clock);
        if (client is not null)
        {
            var factory = new Mock<IHttpClientFactory>();
            factory.Setup(item => item.CreateClient(It.IsAny<string>())).Returns(client);
            services.AddSingleton(factory.Object);
        }
        // The production Redis registration is replaced with one shared in-process backend for these tests.
        services.AddSingleton<IDistributedCache>(backing.Cache);
        return services.BuildServiceProvider();
    }

    private static string NearExpiryToken(IDateTimeProvider clock) =>
        new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(expires: clock.GetUtcNow().AddMinutes(1).UtcDateTime));

    private static HttpResponseMessage RefreshResponse(IDateTimeProvider clock, string refreshToken) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                access_token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(expires: clock.GetUtcNow().AddHours(2).UtcDateTime)),
                refresh_token = refreshToken,
                expires_in = 7200
            }))
        };

    private sealed class MutableClock : IDateTimeProvider
    {
        private long _ticks = DateTimeOffset.UtcNow.UtcTicks;
        public DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
        public void Advance(TimeSpan duration) => Interlocked.Add(ref _ticks, duration.Ticks);
    }

    private sealed class DelegateHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }

    private sealed class SharedStorage
    {
        public SharedDistributedCache Cache { get; } = new();
        public TestLockProvider Locks { get; } = new();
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

}
