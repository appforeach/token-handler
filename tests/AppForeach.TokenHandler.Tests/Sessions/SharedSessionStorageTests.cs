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
        using var context = new SharedSessionContext(firstLifetime: TimeSpan.FromHours(8));
        var sessionId = await context.StoreSessionAsync(ticket: [1, 2, 3]);
        var deadline = (await context.Tokens.GetAsync(sessionId))!.GetParameter(SessionLifecycle.ExpirationParameter);
        deadline.ShouldNotBeNull();

        context.Clock.Advance(TimeSpan.FromHours(3));
        await context.RefreshAsync();
        (await context.TokenService.GetAccessToken(sessionId)).ShouldNotBeNull();
        context.Clock.Advance(TimeSpan.FromHours(4));
        await context.RefreshAsync();
        context.Rotations.ShouldBe(2);
        (await context.Tokens.GetAsync(sessionId))!.GetParameter(SessionLifecycle.ExpirationParameter).ShouldBe(deadline);
        context.Revoked.ShouldBeEmpty();

        context.Clock.Advance(TimeSpan.FromHours(1));
        await context.RefreshAsync();

        context.Rotations.ShouldBe(2);
        context.Revoked.ShouldHaveSingleItem().ShouldContain("token=rotation-2", Case.Sensitive);
        (await context.TokenService.GetAccessToken(sessionId)).ShouldBeNull();
        (await context.Tokens.GetAsync(sessionId)).ShouldBeNull();
        (await context.Tickets.GetAsync(sessionId)).ShouldBeNull();
        (await context.Tokens.GetSessionIdsAsync()).ShouldNotContain(sessionId);

        var lateRenewal = new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(SessionExtensions.SessionIdClaimType, sessionId)], "Cookies")),
            new AuthenticationProperties(), "Cookies");
        var sessionStore = new SessionStore(context.Tickets, context.First.GetRequiredService<ISessionService>(),
            new EphemeralDataProtectionProvider(), context.First.GetRequiredService<ISessionLockService>(), Microsoft.Extensions.Logging.Abstractions.NullLogger<SessionStore>.Instance, context.Tokens);
        await sessionStore.RenewAsync(sessionId, lateRenewal);
        (await context.Tickets.GetAsync(sessionId)).ShouldBeNull();
    }

    [Fact]
    public async Task AbsoluteExpiration_RevokesRotatedTokenWhenRefreshCrossesDeadlineAndCannotResurrectSession()
    {
        var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishRefresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var context = new SharedSessionContext(firstLifetime: TimeSpan.FromHours(8), secondLifetime: TimeSpan.FromHours(8))
        {
            RevocationStatus = HttpStatusCode.BadRequest,
            Refresh = async (clock, cancellationToken) =>
            {
                refreshStarted.TrySetResult();
                await finishRefresh.Task.WaitAsync(cancellationToken);
                return RefreshResponse(clock, "latest");
            }
        };
        var sessionId = await context.StoreSessionAsync();
        context.Clock.Advance(TimeSpan.FromHours(7));

        var refreshTask = context.RefreshAsync();
        await refreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        context.Clock.Advance(TimeSpan.FromHours(1));
        var request = context.TokenService.GetAccessToken(sessionId);
        finishRefresh.TrySetResult();

        (await request).ShouldBeNull();
        await refreshTask;
        context.Revoked.ShouldHaveSingleItem().ShouldContain("token=latest", Case.Sensitive);
        (await context.Tokens.GetAsync(sessionId)).ShouldBeNull();
        (await context.Tickets.GetAsync(sessionId)).ShouldBeNull();
        (await context.Tokens.GetSessionIdsAsync()).ShouldNotContain(sessionId);
    }

    [Fact]
    public async Task AbsoluteExpiration_RejectsLegacySessionImmediatelyEvenWithFreshAccessToken()
    {
        using var context = new SharedSessionContext(secondLifetime: TimeSpan.FromHours(8))
        {
            Refresh = (_, _) => throw new InvalidOperationException("Unexpected refresh request.")
        };
        var accessToken = context.CreateAccessToken(TimeSpan.FromHours(1));
        var sessionId = await context.StoreSessionAsync(accessToken, "legacy");

        (await context.TokenService.GetAccessToken(sessionId)).ShouldBe(accessToken);
        (await context.Second.GetRequiredService<ITokenService>().GetAccessToken(sessionId)).ShouldBeNull();
        context.Revoked.ShouldHaveSingleItem().ShouldContain("token=legacy", Case.Sensitive);
        (await context.Tokens.GetAsync(sessionId)).ShouldBeNull();
        (await context.Tickets.GetAsync(sessionId)).ShouldBeNull();
        (await context.Tokens.GetSessionIdsAsync()).ShouldNotContain(sessionId);
    }

    [Fact]
    public async Task IndependentProvidersShareTokenTicketRefreshWorkerLookupAndLogout()
    {
        using var context = new SharedSessionContext();
        var bffTokens = context.Tokens;
        var workerTokens = context.Second.GetRequiredService<ITokenStorageService>();
        var bffTickets = context.Tickets;
        var workerTickets = context.Second.GetRequiredService<ITicketStorageService>();
        var sessionId = "test-" + Guid.NewGuid().ToString("N");

        await bffTokens.StoreAsync(sessionId, new OpenIdConnectMessage { AccessToken = "first-access", RefreshToken = "refresh" });
        await bffTickets.StoreAsync(sessionId, [1, 2, 3], DateTimeOffset.UtcNow.AddMinutes(10));
        ((await workerTokens.GetAsync(sessionId))?.AccessToken).ShouldBe("first-access");
        (await workerTickets.GetAsync(sessionId)).ShouldBe([1, 2, 3]);
        (await workerTokens.GetSessionIdsAsync()).ShouldContain(sessionId);

        await workerTokens.StoreAsync(sessionId, new OpenIdConnectMessage { AccessToken = "refreshed-access", RefreshToken = "new-refresh" });
        await workerTickets.StoreAsync(sessionId, [4, 5, 6], DateTimeOffset.UtcNow.AddMinutes(20));
        ((await bffTokens.GetAsync(sessionId))?.AccessToken).ShouldBe("refreshed-access");
        (await bffTickets.GetAsync(sessionId)).ShouldBe([4, 5, 6]);

        await context.Second.GetRequiredService<ISessionService>().RemoveAsync(sessionId);
        (await bffTokens.GetAsync(sessionId)).ShouldBeNull();
        (await bffTickets.GetAsync(sessionId)).ShouldBeNull();
        (await bffTokens.GetSessionIdsAsync()).ShouldNotContain(sessionId);
    }

    [Fact]
    public async Task LoginTokenStorageWaitsForTheSessionIndex()
    {
        using var context = new SharedSessionContext();
        var firstTokens = context.First.GetRequiredService<ITokenStorageService>();
        var secondTokens = context.Second.GetRequiredService<ITokenStorageService>();
        var locks = context.First.GetRequiredService<ISessionLockService>();
        await firstTokens.StoreAsync("old", new OpenIdConnectMessage { AccessToken = "old-access" });
        var newToken = new OpenIdConnectMessage { AccessToken = "new-access" };

        Task<string> pendingWrite;
        await using (await locks.AcquireIndexLockAsync())
        {
            pendingWrite = secondTokens.StoreAsync(newToken);
            pendingWrite.IsCompleted.ShouldBeFalse();
            (await firstTokens.GetSessionIdsAsync()).ShouldBe(["old"]);
        }

        var newSessionId = await pendingWrite;
        (await firstTokens.GetSessionIdsAsync()).ShouldContain(newSessionId);
        (await firstTokens.GetAsync(newSessionId)).ShouldNotBeNull().AccessToken.ShouldBe("new-access");
    }

    [Fact]
    public async Task RefreshSkipsLockedSessionAndRefreshesTheAvailableSession()
    {
        using var context = new SharedSessionContext();
        var lockedSession = await context.StoreSessionAsync(refreshToken: "locked");
        var availableSession = await context.StoreSessionAsync(refreshToken: "available");
        var locks = context.First.GetRequiredService<ISessionLockService>();

        await using var sessionLock = await locks.AcquireLockAsync(lockedSession);
        await context.RefreshAsync();

        context.Rotations.ShouldBe(1);
        (await context.Tokens.GetAsync(lockedSession)).ShouldNotBeNull().RefreshToken.ShouldBe("locked");
        (await context.Tokens.GetAsync(availableSession)).ShouldNotBeNull().RefreshToken.ShouldBe("rotation-1");
    }

    [Fact]
    public async Task SharedLockProviderSupportsContentionCancellationAndReleaseAfterFailure()
    {
        using var context = new SharedSessionContext();
        var firstLocks = context.First.GetRequiredService<ISessionLockService>();
        var secondLocks = context.Second.GetRequiredService<ISessionLockService>();
        var sessionId = "test-lock-" + Guid.NewGuid().ToString("N");
        Task<ISessionLockHandle> pendingAcquisition;
        await using (var held = await firstLocks.AcquireLockAsync(sessionId))
        {
            await using var independentSession = await secondLocks.AcquireLockAsync("another-session");
            (await secondLocks.TryAcquireLockAsync(sessionId)).ShouldBeNull();
            pendingAcquisition = secondLocks.AcquireLockAsync(sessionId);
            pendingAcquisition.IsCompleted.ShouldBeFalse();

            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await Should.ThrowAsync<OperationCanceledException>(() => secondLocks.TryAcquireLockAsync(sessionId, cancellation.Token));
        }
        await using (var acquired = await pendingAcquisition)
            acquired.CancellationToken.IsCancellationRequested.ShouldBeFalse();

        (await Should.ThrowAsync<InvalidOperationException>(async () =>
        {
            await using var held = await secondLocks.AcquireLockAsync(sessionId);
            throw new InvalidOperationException("protected operation failed");
        })).ShouldBeOfType<InvalidOperationException>();

        await using var reacquired = await firstLocks.AcquireLockAsync(sessionId);
        reacquired.CancellationToken.IsCancellationRequested.ShouldBeFalse();
    }

    private static ServiceProvider CreateProvider(SharedStorage backing, TimeSpan absoluteLifetime,
        IDateTimeProvider clock, HttpClient client)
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
        services.AddSingleton(clock);
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(item => item.CreateClient(It.IsAny<string>())).Returns(client);
        services.AddSingleton(factory.Object);
        // The production Redis registration is replaced with one shared in-process backend for these tests.
        services.AddSingleton<IDistributedCache>(backing.Cache);
        return services.BuildServiceProvider();
    }

    private sealed class SharedSessionContext : IDisposable
    {
        private readonly HttpClient _client;

        public MutableClock Clock { get; } = new();
        public List<string> Revoked { get; } = [];
        public int Rotations { get; private set; }
        public HttpStatusCode RevocationStatus { get; init; } = HttpStatusCode.OK;
        public Func<IDateTimeProvider, CancellationToken, Task<HttpResponseMessage>>? Refresh { get; init; }

        public ServiceProvider First { get; }
        public ServiceProvider Second { get; }
        public ITokenStorageService Tokens => First.GetRequiredService<ITokenStorageService>();
        public ITicketStorageService Tickets => First.GetRequiredService<ITicketStorageService>();
        public ITokenService TokenService => First.GetRequiredService<ITokenService>();

        public SharedSessionContext(TimeSpan firstLifetime = default, TimeSpan secondLifetime = default)
        {
            var backing = new SharedStorage();
            _client = new HttpClient(new DelegateHandler(SendAsync));
            First = CreateProvider(backing, firstLifetime, Clock, _client);
            Second = CreateProvider(backing, secondLifetime, Clock, _client);
        }

        public string CreateAccessToken(TimeSpan lifetime) =>
            new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(expires: Clock.GetUtcNow().Add(lifetime).UtcDateTime));

        public async Task<string> StoreSessionAsync(string? accessToken = null, string refreshToken = "initial", byte[]? ticket = null)
        {
            var sessionId = await Tokens.StoreAsync(new OpenIdConnectMessage
            {
                AccessToken = accessToken ?? CreateAccessToken(TimeSpan.FromMinutes(1)),
                RefreshToken = refreshToken
            });
            await Tickets.StoreAsync(sessionId, ticket ?? [1], null);
            return sessionId;
        }

        public Task RefreshAsync() =>
            Second.GetRequiredService<IBackgroundTokenRefreshService>().HandleAsync(CancellationToken.None);

        private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/revoke"))
            {
                Revoked.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
                return new HttpResponseMessage(RevocationStatus);
            }

            return Refresh is null
                ? RefreshResponse(Clock, $"rotation-{++Rotations}")
                : await Refresh(Clock, cancellationToken);
        }

        public void Dispose()
        {
            Second.Dispose();
            First.Dispose();
            _client.Dispose();
        }
    }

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
        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) => Task.Delay(delay, cancellationToken);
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
