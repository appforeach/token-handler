using AppForeach.TokenHandler.Configuration.Options;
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
        using var scheduler = new TestScheduler(refresh.Object);

        await scheduler.RunAsync(cancellation.Token);

        refresh.VerifyNoOtherCalls();
    }

    private sealed class TestScheduler(IBackgroundTokenRefreshService refresh) : PeriodicTokenRefreshService(refresh)
    {
        protected override TimeSpan PollingInterval => TimeSpan.FromMinutes(1);

        public Task RunAsync(CancellationToken cancellationToken) => ExecuteAsync(cancellationToken);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task StartAsync_RejectsInvalidPollingInterval(int seconds)
    {
        var refresh = new Mock<IBackgroundTokenRefreshService>();
        using var scheduler = CreateScheduler(refresh.Object, TimeSpan.FromSeconds(seconds));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => scheduler.StartAsync(CancellationToken.None));

        Assert.Contains("PollingInterval", exception.Message);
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
            Assert.Equal(1, Volatile.Read(ref calls));
            elapsed.Restart();
            firstFinished.TrySetResult();
            await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(elapsed.Elapsed >= interval - TimeSpan.FromMilliseconds(15));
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

        Assert.True(receivedToken.IsCancellationRequested);
        refresh.Verify(service => service.HandleAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    private static BackgroundTokenRefreshHostedService CreateScheduler(IBackgroundTokenRefreshService refresh, TimeSpan interval) =>
        new(refresh, Microsoft.Extensions.Options.Options.Create(new TokenHandlerOptions
        {
            BackgroundRefreshOptions = new BackgroundRefreshOptions { Enabled = true, PollingIntervalInMinutes = interval }
        }));
}
