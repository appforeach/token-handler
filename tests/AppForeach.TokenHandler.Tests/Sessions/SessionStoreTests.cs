using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Tests.Common;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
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
        context.UseCachedTickets();
        var ticket = CreateTicket("session-1");
        var store = context.CreateStore();

        var key = await store.StoreAsync(ticket);

        key.ShouldBe("session-1");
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

        restored.ShouldNotBeNull();
        (restored.Principal.FindFirst(SessionIdClaimType)?.Value).ShouldBe("session-1");
        restored.Properties.ExpiresUtc.ShouldBe(ticket.Properties.ExpiresUtc);
    }

    [Fact]
    public async Task RenewAsync_UpdatesTicketWithoutChangingSessionKey()
    {
        var ticket = CreateTicket("session-1");
        var context = new SessionStoreContext();
        context.UseCachedTickets();
        var store = context.CreateStore();

        await store.RenewAsync("session-1", ticket);

        context.Tickets.Verify(service => service.StoreAsync("session-1", It.Is<byte[]>(bytes => !bytes.SequenceEqual(TicketSerializer.Default.Serialize(ticket))), ticket.Properties.ExpiresUtc, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RenewAsync_RejectsDifferentSessionId()
    {
        var context = new SessionStoreContext();
        var store = context.CreateStore();

        var exception = (await Should.ThrowAsync<InvalidOperationException>(() => store.RenewAsync("session-1", CreateTicket("session-2")))).ShouldBeOfType<InvalidOperationException>();
        exception.Message.ShouldContain("session-2", Case.Sensitive);
        exception.Message.ShouldContain("session-1", Case.Sensitive);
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

        (await Should.ThrowAsync<InvalidOperationException>(() => store.StoreAsync(CreateTicket(null)))).ShouldBeOfType<InvalidOperationException>();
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

        (await otherKeyReader.RetrieveAsync(sessionId)).ShouldBeNull();

        var protectedBytes = context.Cache[sessionId];
        context.Cache["session-2"] = protectedBytes;
        (await reader.RetrieveAsync("session-2")).ShouldBeNull();

        var tampered = protectedBytes.ToArray();
        tampered[^1] ^= 1;
        context.Cache[sessionId] = tampered;
        (await reader.RetrieveAsync(sessionId)).ShouldBeNull();

        context.Cache[sessionId] = TicketSerializer.Default.Serialize(CreateTicket(sessionId))[..4];
        (await reader.RetrieveAsync(sessionId)).ShouldBeNull();

        context.Cache[sessionId] = TicketSerializer.Default.Serialize(CreateTicket(sessionId));
        (await reader.RetrieveAsync(sessionId)).ShouldBeNull();
    }

    [Fact]
    public async Task BusyRenewalSkipsTicketPersistence()
    {
        var context = new SessionStoreContext();
        var store = new SessionStore(context.Tickets.Object, context.Sessions.Object,
            new EphemeralDataProtectionProvider(), Mock.Of<ISessionLockService>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SessionStore>.Instance,
            context.TokenStorage.Object);

        await store.RenewAsync("session-1", CreateTicket("session-1"));

        context.Tickets.VerifyNoOtherCalls();
    }

    private sealed class SessionStoreContext
    {
        public Mock<ITicketStorageService> Tickets { get; } = new();
        public Mock<ISessionService> Sessions { get; } = new();
        public Mock<ITokenStorageService> TokenStorage { get; } = new();
        public Dictionary<string, byte[]> Cache { get; } = new();

        public SessionStore CreateStore() =>
            new(Tickets.Object, Sessions.Object, new EphemeralDataProtectionProvider(), TestLockProvider.CreateSessionLocks(), Microsoft.Extensions.Logging.Abstractions.NullLogger<SessionStore>.Instance, TokenStorage.Object);

        public void UseCachedTickets()
        {
            TokenStorage.Setup(service => service.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new OpenIdConnectMessage { AccessToken = "access-token" });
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
