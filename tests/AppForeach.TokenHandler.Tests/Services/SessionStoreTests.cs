using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Authentication;
using Moq;
using System.Security.Claims;

using static AppForeach.TokenHandler.Extensions.SessionExtensions;

namespace AppForeach.TokenHandler.Tests.Services;

public class SessionStoreTests
{
    [Fact]
    public async Task StoreAsync_UsesSessionIdClaimAsTicketKey()
    {
        var tokenStorage = new Mock<ITokenStorageService>();
        var ticket = CreateTicket("session-1");
        var store = new SessionStore(tokenStorage.Object);

        var key = await store.StoreAsync(ticket);

        Assert.Equal("session-1", key);
        tokenStorage.Verify(service => service.StoreTicketAsync("session-1", It.Is<byte[]>(bytes => bytes.SequenceEqual(TicketSerializer.Default.Serialize(ticket))), ticket.Properties.ExpiresUtc, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RetrieveAsync_UsesOpaqueCookieKey()
    {
        var ticket = CreateTicket("session-1");
        var tokenStorage = new Mock<ITokenStorageService>();
        tokenStorage.Setup(service => service.GetTicketAsync("session-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(TicketSerializer.Default.Serialize(ticket));
        var store = new SessionStore(tokenStorage.Object);

        var restored = await store.RetrieveAsync("session-1");

        Assert.NotNull(restored);
        Assert.Equal("session-1", restored.Principal.FindFirst(SessionIdClaimType)?.Value);
        Assert.Equal(ticket.Properties.ExpiresUtc, restored.Properties.ExpiresUtc);
    }

    [Fact]
    public async Task RenewAsync_UpdatesTicketWithoutChangingSessionKey()
    {
        var ticket = CreateTicket("session-1");
        var tokenStorage = new Mock<ITokenStorageService>();
        var store = new SessionStore(tokenStorage.Object);

        await store.RenewAsync("session-1", ticket);

        tokenStorage.Verify(service => service.StoreTicketAsync("session-1", It.Is<byte[]>(bytes => bytes.SequenceEqual(TicketSerializer.Default.Serialize(ticket))), ticket.Properties.ExpiresUtc, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RenewAsync_RejectsDifferentSessionId()
    {
        var store = new SessionStore(Mock.Of<ITokenStorageService>());

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RenewAsync("session-1", CreateTicket("session-2")));
    }

    [Fact]
    public async Task RemoveAsync_RemovesTokenSessionAndTicket()
    {
        var tokenStorage = new Mock<ITokenStorageService>();
        var store = new SessionStore(tokenStorage.Object);

        await store.RemoveAsync("session-1");

        tokenStorage.Verify(service => service.RemoveAsync("session-1", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task StoreAsync_RequiresSessionIdClaim()
    {
        var store = new SessionStore(Mock.Of<ITokenStorageService>());

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.StoreAsync(CreateTicket(null)));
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
