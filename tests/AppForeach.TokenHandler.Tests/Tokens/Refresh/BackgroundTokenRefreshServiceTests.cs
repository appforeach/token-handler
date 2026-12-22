using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Tests.Common;
using AppForeach.TokenHandler.Tokens;
using AppForeach.TokenHandler.Tokens.Refresh;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Moq;

namespace AppForeach.TokenHandler.Tests.Tokens.Refresh;

public class BackgroundTokenRefreshServiceTests
{
    [Fact]
    public async Task HandleAsync_WhenTokenDoesNotNeedRefresh_LeavesSessionUntouched()
    {
        var token = new OpenIdConnectMessage { AccessToken = "valid-access-token" };
        var tokens = new Mock<ITokenStorageService>();
        tokens.Setup(storage => storage.GetSessionIdsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new[] { "session" });
        tokens.Setup(storage => storage.GetAsync("session", It.IsAny<CancellationToken>())).ReturnsAsync(token);
        var tokenService = new Mock<ITokenService>();
        tokenService.Setup(service => service.ShouldRefresh(token)).Returns(false);
        var sessions = new Mock<ISessionService>(MockBehavior.Strict);
        var service = new BackgroundTokenRefreshService(tokens.Object, sessions.Object, tokenService.Object, NullLogger<BackgroundTokenRefreshService>.Instance, TestLockProvider.CreateSessionLocks());

        await service.HandleAsync(CancellationToken.None);

        tokenService.Verify(service => service.ShouldRefresh(token), Times.Once);
        tokenService.Verify(service => service.RefreshAsync(It.IsAny<OpenIdConnectMessage>(), It.IsAny<CancellationToken>()), Times.Never);
        tokens.Verify(storage => storage.StoreAsync(It.IsAny<string>(), It.IsAny<OpenIdConnectMessage>(), It.IsAny<CancellationToken>()), Times.Never);
        sessions.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task HandleAsync_LogsEmptyCycleAtInformationLevel()
    {
        var storage = new Mock<ITokenStorageService>();
        storage.Setup(service => service.GetSessionIdsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Array.Empty<string>());
        var logger = new Mock<ILogger>();
        var loggerFactory = new Mock<ILoggerFactory>();
        loggerFactory.Setup(factory => factory.CreateLogger(It.IsAny<string>())).Returns(logger.Object);
        var service = new BackgroundTokenRefreshService(storage.Object, Mock.Of<ISessionService>(), Mock.Of<ITokenService>(), new Logger<BackgroundTokenRefreshService>(loggerFactory.Object), TestLockProvider.CreateSessionLocks());

        await service.HandleAsync(CancellationToken.None);

        logger.Verify(log => log.Log(LogLevel.Information, It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((state, _) => state.ToString() == "Checking 0 sessions for proactive token refresh."),
            null, It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }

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
        var service = new BackgroundTokenRefreshService(tokens.Object, removal, tokenService.Object, NullLogger<BackgroundTokenRefreshService>.Instance, TestLockProvider.CreateSessionLocks());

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
        var service = new BackgroundTokenRefreshService(tokens.Object, removal, tokenService.Object, NullLogger<BackgroundTokenRefreshService>.Instance, TestLockProvider.CreateSessionLocks());

        await service.HandleAsync(CancellationToken.None);

        tokens.Verify(storage => storage.StoreAsync("session-1", refreshedToken, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HandleAsync_WhenRefreshFails_ContinuesToNextSession(bool throws)
    {
        var first = new OpenIdConnectMessage { AccessToken = "first" };
        var second = new OpenIdConnectMessage { AccessToken = "second" };
        var refreshed = new OpenIdConnectMessage { AccessToken = "refreshed" };
        var tokens = new Mock<ITokenStorageService>();
        tokens.Setup(storage => storage.GetSessionIdsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new[] { "first", "second" });
        tokens.Setup(storage => storage.GetAsync("first", It.IsAny<CancellationToken>())).ReturnsAsync(first);
        tokens.Setup(storage => storage.GetAsync("second", It.IsAny<CancellationToken>())).ReturnsAsync(second);
        var tokenService = new Mock<ITokenService>();
        tokenService.Setup(service => service.ShouldRefresh(It.IsAny<OpenIdConnectMessage>())).Returns(true);
        var failedRefresh = tokenService.Setup(service => service.RefreshAsync(first, It.IsAny<CancellationToken>()));
        if (throws)
        {
            failedRefresh.ThrowsAsync(new HttpRequestException());
        }
        else
        {
            failedRefresh.ReturnsAsync((OpenIdConnectMessage?)null);
        }
        tokenService.Setup(service => service.RefreshAsync(second, It.IsAny<CancellationToken>())).ReturnsAsync(refreshed);
        var service = new BackgroundTokenRefreshService(tokens.Object, Mock.Of<ISessionService>(), tokenService.Object, NullLogger<BackgroundTokenRefreshService>.Instance, TestLockProvider.CreateSessionLocks());

        await service.HandleAsync(CancellationToken.None);

        tokens.Verify(storage => storage.StoreAsync("first", It.IsAny<OpenIdConnectMessage>(), It.IsAny<CancellationToken>()), Times.Never);
        tokens.Verify(storage => storage.StoreAsync("second", refreshed, It.IsAny<CancellationToken>()), Times.Once);
    }
}
