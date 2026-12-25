using AppForeach.TokenHandler.Configuration;
using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Tests.Common;
using AppForeach.TokenHandler.Tokens;
using AppForeach.TokenHandler.Tokens.Refresh;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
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
    public async Task HandleAsync_LogsEmptyIndex()
    {
        var context = new RefreshContext();
        context.Tokens.Setup(service => service.GetSessionIdsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Array.Empty<string>());
        var logger = new LoggingTests.Recorder<BackgroundTokenRefreshService>();

        await context.CreateService(logger: logger).HandleAsync(CancellationToken.None);

        logger.Records.First().ShouldContain("Checking 0 sessions", Case.Sensitive);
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

    [Fact]
    public async Task LogsOnlyPersistedRefreshesAsSuccessful()
    {
        var context = new RefreshContext();
        var logger = new LoggingTests.Recorder<BackgroundTokenRefreshService>();
        var tokens = new OpenIdConnectMessage();
        context.Tokens.Setup(storage => storage.GetSessionIdsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { "one", "two", "three", "stale" });
        context.Tokens.Setup(storage => storage.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(tokens);
        context.Tokens.Setup(storage => storage.GetAsync("stale", It.IsAny<CancellationToken>())).ReturnsAsync((OpenIdConnectMessage?)null);
        context.TokenService.Setup(service => service.ShouldRefresh(tokens)).Returns(true);
        context.TokenService.Setup(service => service.RefreshAsync(tokens, It.IsAny<CancellationToken>())).ReturnsAsync(tokens);
        context.Tokens.Setup(storage => storage.StoreAsync("two", tokens, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("secret"));

        await context.CreateService(logger: logger).HandleAsync(CancellationToken.None);

        logger.Records.Count(record => record.Contains("Refreshed token for session", StringComparison.Ordinal)).ShouldBe(2);
    }

    [Fact]
    public async Task BusyAndExpiredSessionsDoNotRefresh()
    {
        var context = new RefreshContext();
        var logger = new LoggingTests.Recorder<BackgroundTokenRefreshService>();
        var tokens = new OpenIdConnectMessage();
        tokens.SetParameter(SessionLifecycle.ExpirationParameter, "malformed");
        context.Tokens.Setup(storage => storage.GetSessionIdsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { "occupied", "expired" });
        context.Tokens.Setup(storage => storage.GetAsync("expired", It.IsAny<CancellationToken>())).ReturnsAsync(tokens);
        await using var held = await context.Locks.AcquireLockAsync("occupied");

        await context.CreateService(logger: logger).HandleAsync(CancellationToken.None);

        logger.Records.Last().ShouldContain("occupied,expired", Case.Sensitive);
        context.TokenService.Verify(service => service.ShouldRefresh(tokens), Times.Never);
    }

    [Fact]
    public async Task IndexFailureAndCancellationPropagate()
    {
        var context = new RefreshContext();
        var logger = new LoggingTests.Recorder<BackgroundTokenRefreshService>();
        var service = context.CreateService(logger: logger);
        context.Tokens.Setup(storage => storage.GetSessionIdsAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("secret"));

        await Should.ThrowAsync<IOException>(() => service.HandleAsync(CancellationToken.None));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        context.Tokens.Setup(storage => storage.GetSessionIdsAsync(cancellation.Token))
            .ThrowsAsync(new OperationCanceledException(cancellation.Token));
        await Should.ThrowAsync<OperationCanceledException>(() => service.HandleAsync(cancellation.Token));

        logger.Records.ShouldBeEmpty();
    }

    [Fact]
    public async Task LostLockIsLoggedOnce()
    {
        var context = new RefreshContext();
        var logger = new LoggingTests.Recorder<BackgroundTokenRefreshService>();
        using var lost = new CancellationTokenSource();
        var handle = new Mock<ISessionLockHandle>();
        handle.SetupGet(item => item.CancellationToken).Returns(lost.Token);
        var locks = new Mock<ISessionLockService>();
        locks.Setup(service => service.TryAcquireLockAsync("session", CancellationToken.None)).ReturnsAsync(handle.Object);
        context.Tokens.Setup(storage => storage.GetSessionIdsAsync(CancellationToken.None)).ReturnsAsync(new[] { "session" });
        context.Tokens.Setup(storage => storage.GetAsync("session", lost.Token)).Callback(lost.Cancel)
            .ThrowsAsync(new OperationCanceledException(lost.Token));

        await context.CreateService(logger: logger, locks: locks.Object).HandleAsync(CancellationToken.None);

        logger.Records.Count(record => record.Contains("Token refresh failed for session session.", StringComparison.Ordinal)).ShouldBe(1);
    }

    private sealed class RefreshContext
    {
        public ISessionLockService Locks { get; } = TestLockProvider.CreateSessionLocks();
        public Mock<ITokenStorageService> Tokens { get; } = new();
        public Mock<ITokenService> TokenService { get; } = new();
        public Mock<ITicketStorageService> Tickets { get; } = new();

        public BackgroundTokenRefreshService CreateService(ISessionService? sessions = null,
            ILogger<BackgroundTokenRefreshService>? logger = null, ISessionLockService? locks = null) =>
            new(Tokens.Object, sessions ?? new SessionService(Tokens.Object, Tickets.Object),
                TokenService.Object, logger ?? NullLogger<BackgroundTokenRefreshService>.Instance,
                locks ?? Locks, new SessionLifecycle(NullLogger<SessionLifecycle>.Instance),
                Options.Create(new TokenHandlerOptions()), new DateTimeProvider());
    }
}
