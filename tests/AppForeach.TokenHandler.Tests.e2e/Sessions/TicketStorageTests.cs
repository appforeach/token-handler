using AppForeach.TokenHandler.Sessions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace AppForeach.TokenHandler.Tests.e2e.Sessions;

[Trait("Category", "E2E")]
[Trait("Category", "RedisIntegration")]
public sealed class TicketStorageTests : IAsyncLifetime
{
    private readonly RedisServiceContext _context = new();

    [Fact]
    public async Task Ticket_IsSharedAndRenewedUnderSameId()
    {
        var id = _context.NewSessionId();
        var cancellation = _context.CancellationToken;
        var key = "token-handler:ticket:" + id;
        byte[] initial = [1, 2, 3];
        byte[] renewed = [4, 5, 6];
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(10);

        await _context.FirstTickets.StoreAsync(id, initial, expiresAt, cancellation);
        (await _context.SecondTickets.GetAsync(id, cancellation)).ShouldBe(initial);
        await _context.AssertTtlAsync(key, expiresAt);

        var renewedExpiration = expiresAt.AddMinutes(10);
        await _context.SecondTickets.StoreAsync(id, renewed, renewedExpiration, cancellation);
        (await _context.FirstTickets.GetAsync(id, cancellation)).ShouldBe(renewed);
        await _context.AssertTtlAsync(key, renewedExpiration);
    }

    [Fact]
    public async Task TicketExpiration_DoesNotExpireTokenResponse()
    {
        var cancellation = _context.CancellationToken;
        var id = await _context.StoreAsync(new OpenIdConnectMessage { AccessToken = "access", ExpiresIn = "600" });
        await _context.FirstTickets.StoreAsync(id, [1, 2, 3], DateTimeOffset.UtcNow.AddSeconds(3), cancellation);
        (await _context.SecondTickets.GetAsync(id, cancellation)).ShouldNotBeNull();

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        while (await _context.SecondTickets.GetAsync(id, deadline.Token) is not null)
            await Task.Delay(50, deadline.Token);

        (await _context.FirstTickets.GetAsync(id, cancellation)).ShouldBeNull();
        (await _context.FirstTokens.GetAsync(id, cancellation))!.AccessToken.ShouldBe("access");
        (await _context.SecondTokens.GetAsync(id, cancellation))!.AccessToken.ShouldBe("access");
    }

    [Fact]
    public async Task SessionRemoval_RemovesBothRecordsAndIndexAcrossProviders()
    {
        var cancellation = _context.CancellationToken;
        var id = await _context.StoreAsync(new OpenIdConnectMessage { AccessToken = "access", ExpiresIn = "600" });
        await _context.FirstTickets.StoreAsync(id, [1, 2, 3], DateTimeOffset.UtcNow.AddMinutes(10), cancellation);
        (await _context.SecondTickets.GetAsync(id, cancellation)).ShouldNotBeNull();
        (await _context.SecondTokens.GetAsync(id, cancellation)).ShouldNotBeNull();
        (await _context.SecondTokens.GetSessionIdsAsync(cancellation)).ShouldContain(id);

        await using (var sessionLock = await _context.Second.GetRequiredService<ISessionLockService>().AcquireLockAsync(id, cancellation))
        {
            await _context.Second.GetRequiredService<ISessionService>().RemoveAsync(id, sessionLock.CancellationToken);
        }

        (await _context.FirstTickets.GetAsync(id, cancellation)).ShouldBeNull();
        (await _context.FirstTokens.GetAsync(id, cancellation)).ShouldBeNull();
        (await _context.FirstTokens.GetSessionIdsAsync(cancellation)).ShouldNotContain(id);
    }

    public Task InitializeAsync() => _context.InitializeAsync();
    public Task DisposeAsync() => _context.DisposeAsync();
}
