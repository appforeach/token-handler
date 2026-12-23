using AppForeach.TokenHandler.Sessions;
using Medallion.Threading;
using Moq;

namespace AppForeach.TokenHandler.Tests.Sessions;

public class SessionLockServiceTests
{
    [Theory]
    [InlineData(false, "TokenHandler_token-handler:session:session-1:lock")]
    [InlineData(true, "TokenHandler_token-handler:sessions:lock")]
    public async Task AcquireLockAsync_UsesExpectedLockNameAndForwardsCancellation(bool index, string lockName)
    {
        using var cancellation = new CancellationTokenSource();
        var handle = new Mock<IDistributedSynchronizationHandle>();
        handle.SetupGet(item => item.HandleLostToken).Returns(CancellationToken.None);
        var distributedLock = new Mock<IDistributedLock>(MockBehavior.Strict);
        distributedLock.Setup(item => item.AcquireAsync(TimeSpan.FromSeconds(5), cancellation.Token))
            .Returns(new ValueTask<IDistributedSynchronizationHandle>(handle.Object));
        var provider = new Mock<IDistributedLockProvider>(MockBehavior.Strict);
        provider.Setup(item => item.CreateLock(lockName)).Returns(distributedLock.Object);
        var service = new SessionLockService(provider.Object);

        await using var sessionLock = index
            ? await service.AcquireIndexLockAsync(cancellation.Token)
            : await service.AcquireLockAsync("session-1", cancellation.Token);

        provider.VerifyAll();
        distributedLock.VerifyAll();
    }

    [Fact]
    public async Task AcquireLockAsync_HoldsLockUntilDisposedAfterFailure()
    {
        var handle = new Mock<IDistributedSynchronizationHandle>();
        handle.SetupGet(item => item.HandleLostToken).Returns(CancellationToken.None);
        var released = false;
        handle.Setup(item => item.DisposeAsync()).Callback(() => released = true).Returns(ValueTask.CompletedTask);
        var distributedLock = new Mock<IDistributedLock>();
        distributedLock.Setup(item => item.AcquireAsync(It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<IDistributedSynchronizationHandle>(handle.Object));
        var provider = new Mock<IDistributedLockProvider>();
        provider.Setup(item => item.CreateLock(It.IsAny<string>())).Returns(distributedLock.Object);
        var service = new SessionLockService(provider.Object);

        (await Should.ThrowAsync<InvalidOperationException>(async () =>
        {
            await using var sessionLock = await service.AcquireIndexLockAsync();
            released.ShouldBeFalse();
            throw new InvalidOperationException("failed mutation");
        })).ShouldBeOfType<InvalidOperationException>();

        released.ShouldBeTrue();
    }

    [Fact]
    public async Task AcquireLockAsync_ThrowsWhenAcquisitionTimesOut()
    {
        var distributedLock = new Mock<IDistributedLock>();
        distributedLock.Setup(item => item.AcquireAsync(It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("timed out"));
        var provider = new Mock<IDistributedLockProvider>();
        provider.Setup(item => item.CreateLock(It.IsAny<string>())).Returns(distributedLock.Object);

        (await Should.ThrowAsync<TimeoutException>(() => new SessionLockService(provider.Object).AcquireLockAsync("session-1"))).ShouldBeOfType<TimeoutException>();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AcquireLockAsync_ExposesCancellationAndReleasesHandle(bool loseOwnership)
    {
        using var lost = new CancellationTokenSource();
        using var cancellation = new CancellationTokenSource();
        var handle = new Mock<IDistributedSynchronizationHandle>();
        handle.SetupGet(item => item.HandleLostToken).Returns(lost.Token);
        var released = false;
        handle.Setup(item => item.DisposeAsync()).Callback(() => released = true).Returns(ValueTask.CompletedTask);
        var distributedLock = new Mock<IDistributedLock>();
        distributedLock.Setup(item => item.AcquireAsync(It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<IDistributedSynchronizationHandle>(handle.Object));
        var provider = new Mock<IDistributedLockProvider>();
        provider.Setup(item => item.CreateLock(It.IsAny<string>())).Returns(distributedLock.Object);
        var service = new SessionLockService(provider.Object);

        await Should.ThrowAsync<OperationCanceledException>(async () =>
        {
            await using var sessionLock = await service.AcquireLockAsync("session-1", cancellation.Token);
            sessionLock.CancellationToken.IsCancellationRequested.ShouldBeFalse();
            if (loseOwnership)
                lost.Cancel();
            else
                cancellation.Cancel();

            sessionLock.CancellationToken.ThrowIfCancellationRequested();
        });

        released.ShouldBeTrue();
    }
}
