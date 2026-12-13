using AppForeach.TokenHandler.Services;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Moq;

namespace AppForeach.TokenHandler.Tests.Services;

public class TokenServiceTests
{
    [Fact]
    public async Task GetAsync_ReturnsStoredTokenWhenRefreshIsNotNeeded()
    {
        var token = new OpenIdConnectMessage { AccessToken = "access-token" };
        var storage = new Mock<ITokenStorageService>();
        var refresh = new Mock<ITokenRefreshService>();
        storage.Setup(service => service.GetAsync("session-1", It.IsAny<CancellationToken>())).ReturnsAsync(token);
        refresh.Setup(service => service.ShouldRefresh(token, It.IsAny<DateTimeOffset>())).Returns(false);
        var service = new TokenService(storage.Object, refresh.Object);

        var result = await service.GetAsync("session-1");

        Assert.Same(token, result);
        storage.Verify(store => store.StoreAsync(It.IsAny<string>(), It.IsAny<OpenIdConnectMessage>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetAsync_ReturnsNullWhenSessionIsMissing()
    {
        var storage = new Mock<ITokenStorageService>();
        var refresh = new Mock<ITokenRefreshService>();
        storage.Setup(service => service.GetAsync("missing", It.IsAny<CancellationToken>()))
            .ReturnsAsync((OpenIdConnectMessage?)null);
        var service = new TokenService(storage.Object, refresh.Object);

        var result = await service.GetAsync("missing");

        Assert.Null(result);
        refresh.Verify(service => service.ShouldRefresh(It.IsAny<OpenIdConnectMessage>(), It.IsAny<DateTimeOffset>()), Times.Never);
    }

    [Fact]
    public async Task GetAsync_RefreshesAndStoresTokenWhenRefreshIsNeeded()
    {
        var storedToken = new OpenIdConnectMessage { AccessToken = "old-access-token", RefreshToken = "refresh-token" };
        var refreshedToken = new OpenIdConnectMessage { AccessToken = "new-access-token", RefreshToken = "new-refresh-token" };
        var storage = new Mock<ITokenStorageService>();
        var refresh = new Mock<ITokenRefreshService>();
        storage.Setup(service => service.GetAsync("session-1", It.IsAny<CancellationToken>())).ReturnsAsync(storedToken);
        refresh.Setup(service => service.ShouldRefresh(storedToken, It.IsAny<DateTimeOffset>())).Returns(true);
        refresh.Setup(service => service.RefreshAsync(storedToken, It.IsAny<CancellationToken>())).ReturnsAsync(refreshedToken);
        var service = new TokenService(storage.Object, refresh.Object);

        var result = await service.GetAsync("session-1");

        Assert.Same(refreshedToken, result);
        storage.Verify(store => store.StoreAsync("session-1", refreshedToken, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetAsync_ReturnsNullWhenRefreshFails()
    {
        var storedToken = new OpenIdConnectMessage { AccessToken = "old-access-token", RefreshToken = "refresh-token" };
        var storage = new Mock<ITokenStorageService>();
        var refresh = new Mock<ITokenRefreshService>();
        storage.Setup(service => service.GetAsync("session-1", It.IsAny<CancellationToken>())).ReturnsAsync(storedToken);
        refresh.Setup(service => service.ShouldRefresh(storedToken, It.IsAny<DateTimeOffset>())).Returns(true);
        refresh.Setup(service => service.RefreshAsync(storedToken, It.IsAny<CancellationToken>()))
            .ReturnsAsync((OpenIdConnectMessage?)null);
        var service = new TokenService(storage.Object, refresh.Object);

        var result = await service.GetAsync("session-1");

        Assert.Null(result);
        storage.Verify(store => store.StoreAsync(It.IsAny<string>(), It.IsAny<OpenIdConnectMessage>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetAsync_ReturnsNullWhenStoredTokenHasNoAccessToken()
    {
        var storedToken = new OpenIdConnectMessage { AccessToken = " " };
        var storage = new Mock<ITokenStorageService>();
        var refresh = new Mock<ITokenRefreshService>();
        storage.Setup(service => service.GetAsync("session-1", It.IsAny<CancellationToken>())).ReturnsAsync(storedToken);
        refresh.Setup(service => service.ShouldRefresh(storedToken, It.IsAny<DateTimeOffset>())).Returns(false);
        var service = new TokenService(storage.Object, refresh.Object);

        var result = await service.GetAsync("session-1");

        Assert.Null(result);
    }
}
