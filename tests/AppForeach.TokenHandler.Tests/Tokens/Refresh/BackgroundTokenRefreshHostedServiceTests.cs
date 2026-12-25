using AppForeach.TokenHandler.Configuration;
using AppForeach.TokenHandler.Tokens;
using AppForeach.TokenHandler.Tokens.Refresh;
using AppForeach.TokenHandler.Tokens.Refresh.Options;
using System.Diagnostics;
using Moq;

namespace AppForeach.TokenHandler.Tests.Tokens.Refresh;

public class BackgroundTokenRefreshHostedServiceTests
{
    [Fact]
    public async Task ExecuteAsync_WhenAlreadyCancelled_DoesNotStartRefreshCycle()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var refresh = new Mock<IBackgroundTokenRefreshService>(MockBehavior.Strict);
        using var scheduler = CreateScheduler(refresh.Object, TimeSpan.FromMinutes(1));

        await scheduler.StartAsync(cancellation.Token);
        await scheduler.StopAsync(CancellationToken.None);

        refresh.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task StartAsync_RejectsInvalidPollingInterval(int seconds)
    {
        var refresh = new Mock<IBackgroundTokenRefreshService>();
        using var scheduler = CreateScheduler(refresh.Object, TimeSpan.FromSeconds(seconds));

        var exception = (await Should.ThrowAsync<InvalidOperationException>(() => scheduler.StartAsync(CancellationToken.None))).ShouldBeOfType<InvalidOperationException>();

        exception.Message.ShouldContain("PollingInterval", Case.Sensitive);
        refresh.Verify(service => service.HandleAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ExecuteAsync_WaitsForCycleCompletionAndPollingInterval()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var interval = TimeSpan.FromMilliseconds(250);
        var calls = 0;
        var elapsed = Stopwatch.StartNew();
        var refresh = new Mock<IBackgroundTokenRefreshService>();
        refresh.Setup(service => service.HandleAsync(It.IsAny<CancellationToken>()))
            .Returns(async (CancellationToken token) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    firstStarted.TrySetResult();
                    await firstFinished.Task.WaitAsync(token);
                }
                else
                {
                    secondStarted.TrySetResult();
                }
            });

        using var scheduler = CreateScheduler(refresh.Object, interval);
        await scheduler.StartAsync(CancellationToken.None);
        try
        {
            await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(interval + interval);
            Volatile.Read(ref calls).ShouldBe(1);
            elapsed.Restart();
            firstFinished.TrySetResult();
            await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            elapsed.Elapsed.ShouldBeGreaterThanOrEqualTo(interval - TimeSpan.FromMilliseconds(15));
        }
        finally
        {
            await scheduler.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task StopAsync_CancelsActiveCycle()
    {
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refresh = new Mock<IBackgroundTokenRefreshService>();
        refresh.Setup(service => service.HandleAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken token) =>
            {
                started.TrySetResult(token);
                return Task.Delay(Timeout.InfiniteTimeSpan, token);
            });
        using var scheduler = CreateScheduler(refresh.Object, TimeSpan.FromMinutes(1));

        await scheduler.StartAsync(CancellationToken.None);
        var receivedToken = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await scheduler.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        receivedToken.IsCancellationRequested.ShouldBeTrue();
        refresh.Verify(service => service.HandleAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    private static BackgroundTokenRefreshHostedService CreateScheduler(IBackgroundTokenRefreshService refresh, TimeSpan interval) =>
        new(refresh, Microsoft.Extensions.Options.Options.Create(new TokenHandlerOptions
        {
            BackgroundRefreshOptions = new BackgroundRefreshOptions { Enabled = true, PollingIntervalInMinutes = interval }
        }), new DateTimeProvider(), Microsoft.Extensions.Logging.Abstractions.NullLogger<BackgroundTokenRefreshHostedService>.Instance);

    [Fact]
    public void Constructor_StoresDependencies_WhenValidParametersProvided()
    {
        // Arrange
        var mockService = new Mock<IBackgroundTokenRefreshService>();
        using var worker = CreateScheduler(mockService.Object, TimeSpan.FromMinutes(1));

        // Assert
        worker.ShouldNotBeNull();
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsInvalidOperationException_WhenPollingIntervalIsZero()
    {
        // Arrange
        var mockService = new Mock<IBackgroundTokenRefreshService>();
        using var worker = CreateScheduler(mockService.Object, TimeSpan.Zero);
        using var cts = new CancellationTokenSource();

        // Act & Assert
        var exception = (await Should.ThrowAsync<InvalidOperationException>(
            async () => await worker.StartAsync(cts.Token))).ShouldBeOfType<InvalidOperationException>();
        exception.Message.ShouldBe($"{nameof(BackgroundTokenRefreshHostedService)}:PollingInterval must be greater than zero.");
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsInvalidOperationException_WhenPollingIntervalIsNegative()
    {
        // Arrange
        var mockService = new Mock<IBackgroundTokenRefreshService>();
        using var worker = CreateScheduler(mockService.Object, TimeSpan.FromSeconds(-1));
        using var cts = new CancellationTokenSource();

        // Act & Assert
        var exception = (await Should.ThrowAsync<InvalidOperationException>(
            async () => await worker.StartAsync(cts.Token))).ShouldBeOfType<InvalidOperationException>();
        exception.Message.ShouldBe($"{nameof(BackgroundTokenRefreshHostedService)}:PollingInterval must be greater than zero.");
    }

    [Fact]
    public async Task ExecuteAsync_CallsHandleAsync_WhenPollingIntervalIsValid()
    {
        // Arrange
        var mockService = new Mock<IBackgroundTokenRefreshService>();
        using var worker = CreateScheduler(mockService.Object, TimeSpan.FromMilliseconds(10));
        using var cts = new CancellationTokenSource();

        mockService
            .Setup(s => s.HandleAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask)
            .Callback(() => cts.Cancel());

        // Act
        await worker.StartAsync(CancellationToken.None);
        await Task.Delay(100);
        await worker.StopAsync(CancellationToken.None);

        // Assert
        mockService.Verify(s => s.HandleAsync(It.IsAny<CancellationToken>()), Times.AtLeastOnce());
    }

    [Fact]
    public async Task ExecuteAsync_StopsLoop_WhenCancellationRequested()
    {
        // Arrange
        var mockService = new Mock<IBackgroundTokenRefreshService>();
        using var worker = CreateScheduler(mockService.Object, TimeSpan.FromMilliseconds(10));
        using var cts = new CancellationTokenSource();

        mockService
            .Setup(s => s.HandleAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await worker.StartAsync(cts.Token);
        await Task.Delay(50);
        cts.Cancel();
        await worker.StopAsync(CancellationToken.None);

        // Assert
        mockService.Verify(s => s.HandleAsync(It.IsAny<CancellationToken>()), Times.AtLeastOnce());
    }

    [Fact]
    public async Task ExecuteAsync_CallsHandleAsyncMultipleTimes_WhenPollingIntervalElapses()
    {
        // Arrange
        var mockService = new Mock<IBackgroundTokenRefreshService>();
        using var worker = CreateScheduler(mockService.Object, TimeSpan.FromMilliseconds(10));
        using var cts = new CancellationTokenSource();

        var callCount = 0;
        mockService
            .Setup(s => s.HandleAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask)
            .Callback(() =>
            {
                callCount++;
                if (callCount >= 3)
                {
                    cts.Cancel();
                }
            });

        // Act
        await worker.StartAsync(cts.Token);
        await Task.Delay(150);
        await worker.StopAsync(CancellationToken.None);

        // Assert
        callCount.ShouldBeGreaterThanOrEqualTo(3, $"Expected at least 3 calls, but got {callCount}");
        mockService.Verify(s => s.HandleAsync(It.IsAny<CancellationToken>()), Times.AtLeast(3));
    }

    [Fact]
    public async Task ExecuteAsync_PassesCancellationToken_ToHandleAsync()
    {
        // Arrange
        var mockService = new Mock<IBackgroundTokenRefreshService>();
        using var worker = CreateScheduler(mockService.Object, TimeSpan.FromMilliseconds(10));
        using var cts = new CancellationTokenSource();

        CancellationToken? receivedToken = null;
        mockService
            .Setup(s => s.HandleAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask)
            .Callback<CancellationToken>(token =>
            {
                receivedToken = token;
            });

        // Act
        await worker.StartAsync(cts.Token);
        await Task.Delay(50);
        cts.Cancel();
        try
        {
            await worker.StopAsync(CancellationToken.None);
        }
        catch (TaskCanceledException)
        {
            // Expected when cancellation occurs during Task.Delay
        }

        // Assert
        receivedToken.ShouldNotBeNull();
        mockService.Verify(s => s.HandleAsync(It.IsAny<CancellationToken>()), Times.AtLeastOnce());
    }

    [Fact]
    public async Task ExecuteAsync_DelaysForPollingInterval_BetweenCalls()
    {
        // Arrange
        var mockService = new Mock<IBackgroundTokenRefreshService>();
        var pollingInterval = TimeSpan.FromMilliseconds(50);
        using var worker = CreateScheduler(mockService.Object, pollingInterval);
        using var cts = new CancellationTokenSource();

        var callTimes = new List<DateTimeOffset>();
        mockService
            .Setup(s => s.HandleAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask)
            .Callback(() =>
            {
                callTimes.Add(DateTimeOffset.UtcNow);
                if (callTimes.Count >= 2)
                {
                    cts.Cancel();
                }
            });

        // Act
        await worker.StartAsync(cts.Token);
        await Task.Delay(200);
        await worker.StopAsync(CancellationToken.None);

        // Assert
        callTimes.Count.ShouldBeGreaterThanOrEqualTo(2, $"Expected at least 2 calls, but got {callTimes.Count}");
        if (callTimes.Count >= 2)
        {
            var timeBetweenCalls = callTimes[1] - callTimes[0];
            timeBetweenCalls.ShouldBeGreaterThanOrEqualTo(
                pollingInterval - TimeSpan.FromMilliseconds(5),
                $"Time between calls ({timeBetweenCalls.TotalMilliseconds}ms) should be within 5ms of the polling interval ({pollingInterval.TotalMilliseconds}ms)");
        }
    }
}
