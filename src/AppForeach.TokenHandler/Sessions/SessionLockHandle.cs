using Medallion.Threading;

namespace AppForeach.TokenHandler.Sessions;

/// <summary>A held session or session-index lock. Dispose it asynchronously when the operation finishes.</summary>
public interface ISessionLockHandle : IAsyncDisposable
{
    /// <summary>Cancelled when the caller cancels or the lock loses ownership.</summary>
    CancellationToken CancellationToken { get; }
}

internal sealed class SessionLockHandle : ISessionLockHandle
{
    private readonly IDistributedSynchronizationHandle _handle;
    private readonly CancellationTokenSource _linkedCancellation;

    internal SessionLockHandle(IDistributedSynchronizationHandle handle, CancellationToken cancellationToken)
    {
        _handle = handle;
        _linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, handle.HandleLostToken);
        CancellationToken = _linkedCancellation.Token;
    }

    public CancellationToken CancellationToken { get; }

    public async ValueTask DisposeAsync()
    {
        _linkedCancellation.Dispose();
        await _handle.DisposeAsync();
    }
}
