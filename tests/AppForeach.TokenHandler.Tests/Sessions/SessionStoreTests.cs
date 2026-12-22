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
        var ticketStorage = new Mock<ITicketStorageService>();
        var ticket = CreateTicket("session-1");
        var store = new SessionStore(ticketStorage.Object, Mock.Of<ISessionService>(), new EphemeralDataProtectionProvider(), TestLockProvider.CreateSessionLocks());

        var key = await store.StoreAsync(ticket);

        Assert.Equal("session-1", key);
        ticketStorage.Verify(service => service.StoreAsync("session-1", It.Is<byte[]>(bytes => !bytes.SequenceEqual(TicketSerializer.Default.Serialize(ticket))), ticket.Properties.ExpiresUtc, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RetrieveAsync_UsesOpaqueCookieKey()
    {
        var ticket = CreateTicket("session-1");
        var storage = CreateStorage(new Dictionary<string, byte[]>());
        var store = new SessionStore(storage, Mock.Of<ISessionService>(), new EphemeralDataProtectionProvider(), TestLockProvider.CreateSessionLocks());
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
        var ticketStorage = new Mock<ITicketStorageService>();
        var store = new SessionStore(ticketStorage.Object, Mock.Of<ISessionService>(), new EphemeralDataProtectionProvider(), TestLockProvider.CreateSessionLocks());

        await store.RenewAsync("session-1", ticket);

        ticketStorage.Verify(service => service.StoreAsync("session-1", It.Is<byte[]>(bytes => !bytes.SequenceEqual(TicketSerializer.Default.Serialize(ticket))), ticket.Properties.ExpiresUtc, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RenewAsync_RejectsDifferentSessionId()
    {
        var store = new SessionStore(Mock.Of<ITicketStorageService>(), Mock.Of<ISessionService>(), new EphemeralDataProtectionProvider(), TestLockProvider.CreateSessionLocks());

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RenewAsync("session-1", CreateTicket("session-2")));
    }

    [Fact]
    public async Task RemoveAsync_RemovesTokenSessionAndTicket()
    {
        var sessionService = new Mock<ISessionService>();
        var store = new SessionStore(Mock.Of<ITicketStorageService>(), sessionService.Object, new EphemeralDataProtectionProvider(), TestLockProvider.CreateSessionLocks());

        await store.RemoveAsync("session-1");

        sessionService.Verify(service => service.RemoveAsync("session-1", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task StoreAsync_RequiresSessionIdClaim()
    {
        var store = new SessionStore(Mock.Of<ITicketStorageService>(), Mock.Of<ISessionService>(), new EphemeralDataProtectionProvider(), TestLockProvider.CreateSessionLocks());

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.StoreAsync(CreateTicket(null)));
    }

    [Fact]
    public async Task RetrieveAsync_RejectsUnreadableOrMismatchedTickets()
    {
        const string sessionId = "session-1";
        var cache = new Dictionary<string, byte[]>();
        var storage = CreateStorage(cache);
        var provider = new EphemeralDataProtectionProvider();
        var reader = new SessionStore(storage, Mock.Of<ISessionService>(), provider, TestLockProvider.CreateSessionLocks());
        var otherKeyReader = new SessionStore(storage, Mock.Of<ISessionService>(), new EphemeralDataProtectionProvider(), TestLockProvider.CreateSessionLocks());
        await reader.StoreAsync(CreateTicket(sessionId));

        Assert.Null(await otherKeyReader.RetrieveAsync(sessionId));

        var protectedBytes = cache[sessionId];
        cache["session-2"] = protectedBytes;
        Assert.Null(await reader.RetrieveAsync("session-2"));

        var tampered = protectedBytes.ToArray();
        tampered[^1] ^= 1;
        cache[sessionId] = tampered;
        Assert.Null(await reader.RetrieveAsync(sessionId));

        cache[sessionId] = TicketSerializer.Default.Serialize(CreateTicket(sessionId))[..4];
        Assert.Null(await reader.RetrieveAsync(sessionId));

        cache[sessionId] = TicketSerializer.Default.Serialize(CreateTicket(sessionId));
        Assert.Null(await reader.RetrieveAsync(sessionId));
    }

    private static ITicketStorageService CreateStorage(Dictionary<string, byte[]> cache)
    {
        var storage = new Mock<ITicketStorageService>();
        storage.Setup(service => service.StoreAsync(
                It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<DateTimeOffset?>(), It.IsAny<CancellationToken>()))
            .Callback((string key, byte[] bytes, DateTimeOffset? _, CancellationToken _) => cache[key] = bytes)
            .Returns(Task.CompletedTask);
        storage.Setup(service => service.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string key, CancellationToken _) => Task.FromResult(cache.GetValueOrDefault(key)));
        return storage.Object;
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
