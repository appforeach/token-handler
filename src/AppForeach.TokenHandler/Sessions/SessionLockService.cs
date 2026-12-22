using Medallion.Threading;

namespace AppForeach.TokenHandler.Sessions;

/// <summary>Acquires distributed locks for token handler sessions and the session index.</summary>
public interface ISessionLockService
{
    Task<ISessionLockHandle> AcquireLockAsync(string sessionId, CancellationToken cancellationToken = default);
    Task<ISessionLockHandle> AcquireIndexLockAsync(CancellationToken cancellationToken = default);
}

public sealed class SessionLockService(IDistributedLockProvider lockProvider) : ISessionLockService
{
    private const string LockKeyPrefix = "token-handler:session:";
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(5);

    public Task<ISessionLockHandle> AcquireLockAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        return AcquireResourceLockAsync(LockKeyPrefix + sessionId, cancellationToken);
    }

    public Task<ISessionLockHandle> AcquireIndexLockAsync(CancellationToken cancellationToken = default)
        => AcquireResourceLockAsync(TokenStorageService.SessionIndexCacheKey, cancellationToken);

    private async Task<ISessionLockHandle> AcquireResourceLockAsync(string key, CancellationToken cancellationToken)
    {
        var distributedLock = lockProvider.CreateLock($"TokenHandler_{key}:lock");
        var handle = await distributedLock.AcquireAsync(LockTimeout, cancellationToken);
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
