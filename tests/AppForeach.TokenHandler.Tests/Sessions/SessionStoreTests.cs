using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Tests.Common;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Moq;
using System.Security.Claims;

using static AppForeach.TokenHandler.Sessions.Extensions.SessionExtensions;

namespace AppForeach.TokenHandler.Tests.Sessions;

public class SessionStoreTests
{
    [Fact]
    public async Task StoreAsync_UsesSessionIdClaimAsTicketKey()
    {
        var context = new SessionStoreContext();
        var ticket = CreateTicket("session-1");
        var store = context.CreateStore();

        var key = await store.StoreAsync(ticket);

        Assert.Equal("session-1", key);
        context.Tickets.Verify(service => service.StoreAsync("session-1", It.Is<byte[]>(bytes => !bytes.SequenceEqual(TicketSerializer.Default.Serialize(ticket))), ticket.Properties.ExpiresUtc, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RetrieveAsync_UsesOpaqueCookieKey()
    {
        var ticket = CreateTicket("session-1");
        var context = new SessionStoreContext();
        context.UseCachedTickets();
        var store = context.CreateStore();
        await store.StoreAsync(ticket);

        var restored = await store.RetrieveAsync("session-1");

        Assert.NotNull(restored);
        Assert.Equal("session-1", restored.Principal.FindFirst(SessionIdClaimType)?.Value);
        Assert.Equal(ticket.Properties.ExpiresUtc, restored.Properties.ExpiresUtc);
    }

    [Fact]
    public async Task RenewAsync_UpdatesTicketWithoutChangingSessionKey()
    {
        var ticket = CreateTicket("session-1");
        var context = new SessionStoreContext();
        var store = context.CreateStore();

        await store.RenewAsync("session-1", ticket);

        context.Tickets.Verify(service => service.StoreAsync("session-1", It.Is<byte[]>(bytes => !bytes.SequenceEqual(TicketSerializer.Default.Serialize(ticket))), ticket.Properties.ExpiresUtc, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RenewAsync_RejectsDifferentSessionId()
    {
        var context = new SessionStoreContext();
        var store = context.CreateStore();

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RenewAsync("session-1", CreateTicket("session-2")));
    }

    [Fact]
    public async Task RemoveAsync_RemovesTokenSessionAndTicket()
    {
        var context = new SessionStoreContext();
        var store = context.CreateStore();

        await store.RemoveAsync("session-1");

        context.Sessions.Verify(service => service.RemoveAsync("session-1", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task StoreAsync_RequiresSessionIdClaim()
    {
        var context = new SessionStoreContext();
        var store = context.CreateStore();

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.StoreAsync(CreateTicket(null)));
    }

    [Fact]
    public async Task RetrieveAsync_RejectsUnreadableOrMismatchedTickets()
    {
        const string sessionId = "session-1";
        var context = new SessionStoreContext();
        context.UseCachedTickets();
        var reader = context.CreateStore();
        var otherKeyReader = context.CreateStore();
        await reader.StoreAsync(CreateTicket(sessionId));

        Assert.Null(await otherKeyReader.RetrieveAsync(sessionId));

        var protectedBytes = context.Cache[sessionId];
        context.Cache["session-2"] = protectedBytes;
        Assert.Null(await reader.RetrieveAsync("session-2"));

        var tampered = protectedBytes.ToArray();
        tampered[^1] ^= 1;
        context.Cache[sessionId] = tampered;
        Assert.Null(await reader.RetrieveAsync(sessionId));

        context.Cache[sessionId] = TicketSerializer.Default.Serialize(CreateTicket(sessionId))[..4];
        Assert.Null(await reader.RetrieveAsync(sessionId));

        context.Cache[sessionId] = TicketSerializer.Default.Serialize(CreateTicket(sessionId));
        Assert.Null(await reader.RetrieveAsync(sessionId));
    }

    private sealed class SessionStoreContext
    {
        public Mock<ITicketStorageService> Tickets { get; } = new();
        public Mock<ISessionService> Sessions { get; } = new();
        public Dictionary<string, byte[]> Cache { get; } = new();

        public SessionStore CreateStore() =>
            new(Tickets.Object, Sessions.Object, new EphemeralDataProtectionProvider(), TestLockProvider.CreateSessionLocks());

        public void UseCachedTickets()
        {
            Tickets.Setup(service => service.StoreAsync(
                    It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<DateTimeOffset?>(), It.IsAny<CancellationToken>()))
                .Callback((string key, byte[] bytes, DateTimeOffset? _, CancellationToken _) => Cache[key] = bytes)
                .Returns(Task.CompletedTask);
            Tickets.Setup(service => service.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns((string key, CancellationToken _) => Task.FromResult(Cache.GetValueOrDefault(key)));
        }
    }

    private static AuthenticationTicket CreateTicket(string? sessionId)
    {
        var claims = sessionId is null
            ? Array.Empty<Claim>()
            : [new Claim(SessionIdClaimType, sessionId)];
        return new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity(claims, "Cookies")),
            new AuthenticationProperties { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(10) },
            "Cookies");
    }
}
