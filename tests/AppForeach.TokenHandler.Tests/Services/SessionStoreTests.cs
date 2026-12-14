using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Authentication;
using Moq;
using System.Security.Claims;

namespace AppForeach.TokenHandler.Tests.Services;

public class SessionStoreTests
{
    [Fact]
    public async Task StoreAsync_UsesSessionIdClaimAsTicketKey()
    {
        var tokenService = new Mock<ITokenService>();
        var ticket = CreateTicket("session-1");
        var store = new SessionStore(tokenService.Object);

        var key = await store.StoreAsync(ticket);

        Assert.Equal("session-1", key);
        tokenService.Verify(service => service.StoreTicketAsync("session-1", ticket, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RetrieveAsync_UsesOpaqueCookieKey()
    {
        var ticket = CreateTicket("session-1");
        var tokenService = new Mock<ITokenService>();
        tokenService.Setup(service => service.GetTicketAsync("session-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(ticket);
        var store = new SessionStore(tokenService.Object);

        var restored = await store.RetrieveAsync("session-1");

        Assert.Same(ticket, restored);
    }

    [Fact]
    public async Task RenewAsync_UpdatesTicketWithoutChangingSessionKey()
    {
        var ticket = CreateTicket("session-1");
        var tokenService = new Mock<ITokenService>();
        var store = new SessionStore(tokenService.Object);

        await store.RenewAsync("session-1", ticket);

        tokenService.Verify(service => service.StoreTicketAsync("session-1", ticket, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RenewAsync_RejectsDifferentSessionId()
    {
        var store = new SessionStore(Mock.Of<ITokenService>());

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RenewAsync("session-1", CreateTicket("session-2")));
    }

    [Fact]
    public async Task RemoveAsync_RemovesTokenSessionAndTicket()
    {
        var tokenService = new Mock<ITokenService>();
        var store = new SessionStore(tokenService.Object);

        await store.RemoveAsync("session-1");

        tokenService.Verify(service => service.RemoveSessionAsync("session-1", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task StoreAsync_RequiresSessionIdClaim()
    {
        var store = new SessionStore(Mock.Of<ITokenService>());

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.StoreAsync(CreateTicket(null)));
    }

    private static AuthenticationTicket CreateTicket(string? sessionId)
    {
        var claims = sessionId is null
            ? Array.Empty<Claim>()
            : [new Claim(SessionStore.SessionIdClaimType, sessionId)];
        return new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity(claims, "Cookies")),
            new AuthenticationProperties { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(10) },
            "Cookies");
    }
}
