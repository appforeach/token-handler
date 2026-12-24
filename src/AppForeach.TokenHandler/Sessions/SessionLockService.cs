using Medallion.Threading;

namespace AppForeach.TokenHandler.Sessions;

/// <summary>Acquires distributed locks for token handler sessions and the session index.</summary>
public interface ISessionLockService
{
    Task<ISessionLockHandle> AcquireLockAsync(string sessionId, CancellationToken cancellationToken = default);
    Task<ISessionLockHandle> AcquireIndexLockAsync(CancellationToken cancellationToken = default);

    /// <summary>Attempts to lock the session once and returns null if the lock is held.</summary>
    Task<ISessionLockHandle?> TryAcquireLockAsync(string sessionId, CancellationToken cancellationToken = default);
}

/// <summary>A required session or session-index lock could not be acquired within the timeout.</summary>
public sealed class SessionLockUnavailableException(Exception innerException)
    : TimeoutException("Timed out acquiring a token handler lock.", innerException);

public sealed class SessionLockService(IDistributedLockProvider lockProvider) : ISessionLockService
{
    private const string LockKeyPrefix = "token-handler:session:";
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(5);

    public Task<ISessionLockHandle> AcquireLockAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        return AcquireResourceLockAsync(LockKeyPrefix + sessionId, cancellationToken);
    }

    public async Task<ISessionLockHandle?> TryAcquireLockAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        cancellationToken.ThrowIfCancellationRequested();
        var distributedLock = lockProvider.CreateLock($"TokenHandler_{LockKeyPrefix}{sessionId}:lock");
        var handle = await distributedLock.TryAcquireAsync(TimeSpan.Zero, cancellationToken);
        return handle is null ? null : await WrapHandleAsync(handle, cancellationToken);
    }

    public Task<ISessionLockHandle> AcquireIndexLockAsync(CancellationToken cancellationToken = default)
        => AcquireResourceLockAsync(TokenStorageService.SessionIndexCacheKey, cancellationToken);

    private async Task<ISessionLockHandle> AcquireResourceLockAsync(string key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var distributedLock = lockProvider.CreateLock($"TokenHandler_{key}:lock");
        IDistributedSynchronizationHandle handle;
        try
        {
            handle = await distributedLock.AcquireAsync(LockTimeout, cancellationToken);
        }
        catch (TimeoutException exception)
        {
            throw new SessionLockUnavailableException(exception);
        }

        return await WrapHandleAsync(handle, cancellationToken);
    }

    private static async Task<ISessionLockHandle> WrapHandleAsync(IDistributedSynchronizationHandle handle,
        CancellationToken cancellationToken)
    {
        try
        {
            return new SessionLockHandle(handle, cancellationToken);
        }
        catch
        {
            await handle.DisposeAsync();
            throw;
        }
    }
}
