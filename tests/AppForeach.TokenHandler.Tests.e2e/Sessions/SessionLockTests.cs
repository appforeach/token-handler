using AppForeach.TokenHandler.Sessions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace AppForeach.TokenHandler.Tests.e2e.Sessions;

[Trait("Category", "E2E")]
[Trait("Category", "RedisIntegration")]
public sealed class SessionLockTests : IAsyncLifetime
{
    private readonly RedisServiceContext _context = new();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Lock_ContendsUntilOtherProviderReleasesIt(bool indexLock)
    {
        var id = _context.NewSessionId();
        var cancellation = _context.CancellationToken;
        Task<ISessionLockHandle> waiting;
        bool wasWaiting;
        await using (var held = await AcquireAsync(_context.First, id, indexLock, cancellation))
        {
            waiting = AcquireAsync(_context.Second, id, indexLock, cancellation);
            wasWaiting = await Task.WhenAny(waiting, Task.Delay(150, cancellation)) != waiting;
        }

        await using var acquired = await waiting;
        wasWaiting.ShouldBeTrue();
        acquired.CancellationToken.IsCancellationRequested.ShouldBeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Lock_CancelsWaitingAcquisitionAndAllowsReacquisition(bool indexLock)
    {
        var id = _context.NewSessionId();
        var cancellation = _context.CancellationToken;
        using var waitingCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        await using (var held = await AcquireAsync(_context.First, id, indexLock, cancellation))
        {
            var waiting = AcquireAsync(_context.Second, id, indexLock, waitingCancellation.Token);
            waitingCancellation.Cancel();
            await Should.ThrowAsync<OperationCanceledException>(async () =>
            {
                await using var unexpectedlyAcquired = await waiting;
            });
        }

        await using var acquired = await AcquireAsync(_context.Second, id, indexLock, cancellation);
        acquired.CancellationToken.IsCancellationRequested.ShouldBeFalse();
    }

    [Fact]
    public async Task ConcurrentProviders_PreserveAllIndexAdditionsAndRemovals()
    {
        var cancellation = _context.CancellationToken;
        var existing = Enumerable.Range(0, 8).Select(_ => _context.NewSessionId()).ToArray();
        foreach (var id in existing)
            await _context.FirstTokens.StoreAsync(id, new OpenIdConnectMessage { AccessToken = "original" }, cancellation);

        var added = Enumerable.Range(0, 8).Select(_ => _context.NewSessionId()).ToArray();
        var first = _context.FirstTokens;
        var second = _context.SecondTokens;
        await Task.WhenAll(added.Select((id, index) => (index % 2 == 0 ? first : second)
                .StoreAsync(id, new OpenIdConnectMessage { AccessToken = "new" }, cancellation))
            .Concat(existing.Select((id, index) => (index % 2 == 0 ? second : first).RemoveAsync(id, cancellation))));

        foreach (var provider in new[] { first, second })
        {
            var index = await provider.GetSessionIdsAsync(cancellation);
            added.ShouldAllBe(id => index.Contains(id));
            existing.ShouldAllBe(id => !index.Contains(id));
        }
    }

    private static Task<ISessionLockHandle> AcquireAsync(IServiceProvider provider, string id, bool indexLock, CancellationToken cancellation)
    {
        var locks = provider.GetRequiredService<ISessionLockService>();
        return indexLock ? locks.AcquireIndexLockAsync(cancellation) : locks.AcquireLockAsync(id, cancellation);
    }

    public Task InitializeAsync() => _context.InitializeAsync();
    public Task DisposeAsync() => _context.DisposeAsync();
}
