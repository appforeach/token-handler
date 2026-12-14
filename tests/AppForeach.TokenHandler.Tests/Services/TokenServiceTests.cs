using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Moq;
using System.Security.Claims;

namespace AppForeach.TokenHandler.Tests.Services;

public class TokenServiceTests
{
    [Fact]
    public async Task CreateSessionAsync_StoresTokenAndReturnsSessionId()
    {
        var token = new OpenIdConnectMessage { AccessToken = "access-token" };
        var storage = new Mock<ITokenStorageService>();
        var refresh = new Mock<ITokenRefreshService>();
        var service = new TokenService(storage.Object, refresh.Object);

        var sessionId = await service.CreateSession(token);

        Assert.True(Guid.TryParse(sessionId, out _));
        storage.Verify(store => store.StoreAsync(sessionId, token, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateSessionAsync_PropagatesStorageFailure()
    {
        var token = new OpenIdConnectMessage { AccessToken = "access-token" };
        var storage = new Mock<ITokenStorageService>();
        var refresh = new Mock<ITokenRefreshService>();
        storage.Setup(store => store.StoreAsync(It.IsAny<string>(), token, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Storage failed."));
        var service = new TokenService(storage.Object, refresh.Object);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.CreateSession(token));

        Assert.Equal("Storage failed.", exception.Message);
    }

    [Fact]
    public async Task TicketMethods_SerializeAndRestoreAuthenticationTicket()
    {
        var storage = new Mock<ITokenStorageService>();
        var refresh = new Mock<ITokenRefreshService>();
        var ticket = new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "alice")], "Cookies")),
            new AuthenticationProperties { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(15) },
            "Cookies");
        byte[]? serializedTicket = null;
        storage.Setup(store => store.StoreTicketAsync("session-1", It.IsAny<byte[]>(), ticket.Properties.ExpiresUtc, It.IsAny<CancellationToken>()))
            .Callback<string, byte[], DateTimeOffset?, CancellationToken>((_, bytes, _, _) => serializedTicket = bytes)
            .Returns(Task.CompletedTask);
        storage.Setup(store => store.GetTicketAsync("session-1", It.IsAny<CancellationToken>()))
            .Returns(() => ValueTask.FromResult(serializedTicket));
        var service = new TokenService(storage.Object, refresh.Object);

        await service.StoreTicketAsync("session-1", ticket);
        var restored = await service.GetTicketAsync("session-1");

        Assert.Equal("alice", restored?.Principal.Identity?.Name);
        Assert.Equal("Cookies", restored?.AuthenticationScheme);
        Assert.Equal(ticket.Properties.ExpiresUtc, restored?.Properties.ExpiresUtc);
    }

    [Fact]
    public async Task GetAccessToken_ReturnsAccessTokenWhenRefreshIsNotNeeded()
    {
        var token = new OpenIdConnectMessage { AccessToken = "access-token" };
        var storage = new Mock<ITokenStorageService>();
        var refresh = new Mock<ITokenRefreshService>();
        storage.Setup(service => service.GetAsync("session-1", It.IsAny<CancellationToken>())).ReturnsAsync(token);
        refresh.Setup(service => service.ShouldRefresh(token)).Returns(false);
        var service = new TokenService(storage.Object, refresh.Object);

        var result = await service.GetAccessToken("session-1");

        Assert.Equal("access-token", result);
        storage.Verify(store => store.StoreAsync(It.IsAny<string>(), It.IsAny<OpenIdConnectMessage>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetAccessToken_ReturnsNullWhenSessionIsMissing()
    {
        var storage = new Mock<ITokenStorageService>();
        var refresh = new Mock<ITokenRefreshService>();
        storage.Setup(service => service.GetAsync("missing", It.IsAny<CancellationToken>()))
            .ReturnsAsync((OpenIdConnectMessage?)null);
        var service = new TokenService(storage.Object, refresh.Object);

        var result = await service.GetAccessToken("missing");

        Assert.Null(result);
        refresh.Verify(service => service.ShouldRefresh(It.IsAny<OpenIdConnectMessage>()), Times.Never);
    }

    [Fact]
    public async Task GetAccessToken_RefreshesAndStoresTokenWhenRefreshIsNeeded()
    {
        var storedToken = new OpenIdConnectMessage { AccessToken = "old-access-token", RefreshToken = "refresh-token" };
        var refreshedToken = new OpenIdConnectMessage { AccessToken = "new-access-token", RefreshToken = "new-refresh-token" };
        var storage = new Mock<ITokenStorageService>();
        var refresh = new Mock<ITokenRefreshService>();
        storage.Setup(service => service.GetAsync("session-1", It.IsAny<CancellationToken>())).ReturnsAsync(storedToken);
        refresh.Setup(service => service.ShouldRefresh(storedToken)).Returns(true);
        refresh.Setup(service => service.RefreshAsync(storedToken, It.IsAny<CancellationToken>())).ReturnsAsync(refreshedToken);
        var service = new TokenService(storage.Object, refresh.Object);

        var result = await service.GetAccessToken("session-1");

        Assert.Equal("new-access-token", result);
        storage.Verify(store => store.StoreAsync("session-1", refreshedToken, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetAccessToken_ReturnsNullWhenRefreshFails()
    {
        var storedToken = new OpenIdConnectMessage { AccessToken = "old-access-token", RefreshToken = "refresh-token" };
        var storage = new Mock<ITokenStorageService>();
        var refresh = new Mock<ITokenRefreshService>();
        storage.Setup(service => service.GetAsync("session-1", It.IsAny<CancellationToken>())).ReturnsAsync(storedToken);
        refresh.Setup(service => service.ShouldRefresh(storedToken)).Returns(true);
        refresh.Setup(service => service.RefreshAsync(storedToken, It.IsAny<CancellationToken>()))
            .ReturnsAsync((OpenIdConnectMessage?)null);
        var service = new TokenService(storage.Object, refresh.Object);

        var result = await service.GetAccessToken("session-1");

        Assert.Null(result);
        storage.Verify(store => store.StoreAsync(It.IsAny<string>(), It.IsAny<OpenIdConnectMessage>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetAccessToken_ReturnsNullWhenStoredTokenHasNoAccessToken()
    {
        var storedToken = new OpenIdConnectMessage { AccessToken = " " };
        var storage = new Mock<ITokenStorageService>();
        var refresh = new Mock<ITokenRefreshService>();
        storage.Setup(service => service.GetAsync("session-1", It.IsAny<CancellationToken>())).ReturnsAsync(storedToken);
        refresh.Setup(service => service.ShouldRefresh(storedToken)).Returns(false);
        var service = new TokenService(storage.Object, refresh.Object);

        var result = await service.GetAccessToken("session-1");

        Assert.Null(result);
    }
}
