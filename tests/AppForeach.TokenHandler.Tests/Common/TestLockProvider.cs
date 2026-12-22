using AppForeach.TokenHandler.Sessions;
using Medallion.Threading;
using Moq;
using System.Collections.Concurrent;

namespace AppForeach.TokenHandler.Tests.Common;

internal sealed class TestLockProvider : IDistributedLockProvider
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _semaphores = new(StringComparer.Ordinal);

    internal static ISessionLockService CreateSessionLocks() =>
        new SessionLockService(new TestLockProvider());

    public IDistributedLock CreateLock(string name)
    {
        var semaphore = _semaphores.GetOrAdd(name, _ => new SemaphoreSlim(1, 1));
        var distributedLock = new Mock<IDistributedLock>();
        distributedLock.SetupGet(item => item.Name).Returns(name);
        distributedLock.Setup(item => item.AcquireAsync(It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .Returns(async (TimeSpan? timeout, CancellationToken cancellationToken) =>
            {
                var acquired = timeout is { } wait
                    ? await semaphore.WaitAsync(wait, cancellationToken)
                    : await WaitIndefinitelyAsync(semaphore, cancellationToken);
                if (!acquired)
                    throw new TimeoutException("Timed out waiting for the in-process test lock.");

                var handle = new Mock<IDistributedSynchronizationHandle>();
                handle.SetupGet(item => item.HandleLostToken).Returns(CancellationToken.None);
                var released = 0;
                handle.Setup(item => item.DisposeAsync()).Callback(() =>
                {
                    if (Interlocked.Exchange(ref released, 1) == 0)
                        semaphore.Release();
                }).Returns(ValueTask.CompletedTask);
                return handle.Object;
            });
        return distributedLock.Object;
    }

    private static async Task<bool> WaitIndefinitelyAsync(SemaphoreSlim semaphore, CancellationToken cancellationToken)
    {
        await semaphore.WaitAsync(cancellationToken);
        return true;
    }
}
