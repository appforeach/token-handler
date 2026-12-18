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
        var refresh = new Mock<ITokenRefreshService>();
        var service = new ExpiringTokensRefreshService(tokens.Object, removal, refresh.Object, NullLogger<ExpiringTokensRefreshService>.Instance);

        await service.HandleAsync(CancellationToken.None);

        tickets.Verify(storage => storage.RemoveAsync("session-1", It.IsAny<CancellationToken>()), Times.Once);
        tokens.Verify(storage => storage.RemoveAsync("session-1", It.IsAny<CancellationToken>()), Times.Once);
    }
}
