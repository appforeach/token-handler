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
        var context = new RefreshContext();
        context.Tokens.Setup(storage => storage.GetSessionIdsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new[] { "session" });
        context.Tokens.Setup(storage => storage.GetAsync("session", It.IsAny<CancellationToken>())).ReturnsAsync(token);
        context.TokenService.Setup(service => service.ShouldRefresh(token)).Returns(false);
        var sessions = new Mock<ISessionService>(MockBehavior.Strict);
        var service = context.CreateService(sessions: sessions.Object);

        await service.HandleAsync(CancellationToken.None);

        context.TokenService.Verify(service => service.ShouldRefresh(token), Times.Once);
        context.TokenService.Verify(service => service.RefreshAsync(It.IsAny<OpenIdConnectMessage>(), It.IsAny<CancellationToken>()), Times.Never);
        context.Tokens.Verify(storage => storage.StoreAsync(It.IsAny<string>(), It.IsAny<OpenIdConnectMessage>(), It.IsAny<CancellationToken>()), Times.Never);
        sessions.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task HandleAsync_LogsEmptyCycleAtInformationLevel()
    {
        var context = new RefreshContext();
        context.Tokens.Setup(service => service.GetSessionIdsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Array.Empty<string>());
        var logger = new Mock<ILogger>();
        var loggerFactory = new Mock<ILoggerFactory>();
        loggerFactory.Setup(factory => factory.CreateLogger(It.IsAny<string>())).Returns(logger.Object);
        var service = context.CreateService(sessions: Mock.Of<ISessionService>(), logger: new Logger<BackgroundTokenRefreshService>(loggerFactory.Object));

        await service.HandleAsync(CancellationToken.None);

        logger.Verify(log => log.Log(LogLevel.Information, It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((state, _) => state.ToString() == "Checking 0 sessions for proactive token refresh."),
            null, It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }

    [Fact]
    public async Task HandleAsync_WhenIndexedTokenIsMissing_RemovesTicketTokenAndIndex()
    {
        var context = new RefreshContext();
        context.Tokens.Setup(storage => storage.GetSessionIdsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { "session-1" });
        context.Tokens.Setup(storage => storage.GetAsync("session-1", It.IsAny<CancellationToken>()))
            .Returns(ValueTask.FromResult<OpenIdConnectMessage?>(null));
        var service = context.CreateService();

        await service.HandleAsync(CancellationToken.None);

        context.Tickets.Verify(storage => storage.RemoveAsync("session-1", It.IsAny<CancellationToken>()), Times.Once);
        context.Tokens.Verify(storage => storage.RemoveAsync("session-1", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleAsync_WhenTokenNeedsRefresh_StoresRefreshedResponse()
    {
        var storedToken = new OpenIdConnectMessage { AccessToken = "old-access-token", RefreshToken = "refresh-token" };
        var refreshedToken = new OpenIdConnectMessage { AccessToken = "new-access-token", RefreshToken = "new-refresh-token" };
        var context = new RefreshContext();
        context.Tokens.Setup(storage => storage.GetSessionIdsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new[] { "session-1" });
        context.Tokens.Setup(storage => storage.GetAsync("session-1", It.IsAny<CancellationToken>())).ReturnsAsync(storedToken);
        context.TokenService.Setup(service => service.ShouldRefresh(storedToken)).Returns(true);
        context.TokenService.Setup(service => service.RefreshAsync(storedToken, It.IsAny<CancellationToken>())).ReturnsAsync(refreshedToken);
        var service = context.CreateService();

        await service.HandleAsync(CancellationToken.None);

        context.Tokens.Verify(storage => storage.StoreAsync("session-1", refreshedToken, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HandleAsync_WhenRefreshFails_ContinuesToNextSession(bool throws)
    {
        var first = new OpenIdConnectMessage { AccessToken = "first" };
        var second = new OpenIdConnectMessage { AccessToken = "second" };
        var refreshed = new OpenIdConnectMessage { AccessToken = "refreshed" };
        var context = new RefreshContext();
        context.Tokens.Setup(storage => storage.GetSessionIdsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new[] { "first", "second" });
        context.Tokens.Setup(storage => storage.GetAsync("first", It.IsAny<CancellationToken>())).ReturnsAsync(first);
        context.Tokens.Setup(storage => storage.GetAsync("second", It.IsAny<CancellationToken>())).ReturnsAsync(second);
        context.TokenService.Setup(service => service.ShouldRefresh(It.IsAny<OpenIdConnectMessage>())).Returns(true);
        var failedRefresh = context.TokenService.Setup(service => service.RefreshAsync(first, It.IsAny<CancellationToken>()));
        if (throws)
        {
            failedRefresh.ThrowsAsync(new HttpRequestException());
        }
        else
        {
            failedRefresh.ReturnsAsync((OpenIdConnectMessage?)null);
        }
        context.TokenService.Setup(service => service.RefreshAsync(second, It.IsAny<CancellationToken>())).ReturnsAsync(refreshed);
        var service = context.CreateService(sessions: Mock.Of<ISessionService>());

        await service.HandleAsync(CancellationToken.None);

        context.Tokens.Verify(storage => storage.StoreAsync("first", It.IsAny<OpenIdConnectMessage>(), It.IsAny<CancellationToken>()), Times.Never);
        context.Tokens.Verify(storage => storage.StoreAsync("second", refreshed, It.IsAny<CancellationToken>()), Times.Once);
    }

    private sealed class RefreshContext
    {
        public Mock<ITokenStorageService> Tokens { get; } = new();
        public Mock<ITokenService> TokenService { get; } = new();
        public Mock<ITicketStorageService> Tickets { get; } = new();

        public BackgroundTokenRefreshService CreateService(ISessionService? sessions = null,
            ILogger<BackgroundTokenRefreshService>? logger = null) =>
            new(Tokens.Object, sessions ?? new SessionService(Tokens.Object, Tickets.Object),
                TokenService.Object, logger ?? NullLogger<BackgroundTokenRefreshService>.Instance,
                TestLockProvider.CreateSessionLocks());
    }
}
