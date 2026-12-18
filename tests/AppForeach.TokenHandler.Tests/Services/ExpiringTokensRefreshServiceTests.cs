using AppForeach.TokenHandler.Services;
using AppForeach.TokenHandler.Services.Expiring_Sessions_Refresh;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Moq;

namespace AppForeach.TokenHandler.Tests.Services;

public class ExpiringTokensRefreshServiceTests
{
    [Fact]
    public async Task HandleAsync_WhenIndexedTokenIsMissing_RemovesTicketTokenAndIndex()
    {
        var tokens = new Mock<ITokenStorageService>();
        tokens.Setup(storage => storage.GetSessionIdsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { "session-1" });
        tokens.Setup(storage => storage.GetAsync("session-1", It.IsAny<CancellationToken>()))
            .Returns(ValueTask.FromResult<OpenIdConnectMessage?>(null));
        var tickets = new Mock<ITicketStorageService>();
        var removal = new SessionService(tokens.Object, tickets.Object);
        var tokenService = new Mock<ITokenService>();
        var service = new ExpiringTokensRefreshService(tokens.Object, removal, tokenService.Object, NullLogger<ExpiringTokensRefreshService>.Instance);

        await service.HandleAsync(CancellationToken.None);

        tickets.Verify(storage => storage.RemoveAsync("session-1", It.IsAny<CancellationToken>()), Times.Once);
        tokens.Verify(storage => storage.RemoveAsync("session-1", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleAsync_WhenTokenNeedsRefresh_StoresRefreshedResponse()
    {
        var storedToken = new OpenIdConnectMessage { AccessToken = "old-access-token", RefreshToken = "refresh-token" };
        var refreshedToken = new OpenIdConnectMessage { AccessToken = "new-access-token", RefreshToken = "new-refresh-token" };
        var tokens = new Mock<ITokenStorageService>();
        tokens.Setup(storage => storage.GetSessionIdsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new[] { "session-1" });
        tokens.Setup(storage => storage.GetAsync("session-1", It.IsAny<CancellationToken>())).ReturnsAsync(storedToken);
        var tickets = new Mock<ITicketStorageService>();
        var removal = new SessionService(tokens.Object, tickets.Object);
        var tokenService = new Mock<ITokenService>();
        tokenService.Setup(service => service.ShouldRefresh(storedToken)).Returns(true);
        tokenService.Setup(service => service.RefreshAsync(storedToken, It.IsAny<CancellationToken>())).ReturnsAsync(refreshedToken);
        var service = new ExpiringTokensRefreshService(tokens.Object, removal, tokenService.Object, NullLogger<ExpiringTokensRefreshService>.Instance);

        await service.HandleAsync(CancellationToken.None);

        tokens.Verify(storage => storage.StoreAsync("session-1", refreshedToken, It.IsAny<CancellationToken>()), Times.Once);
    }
}
