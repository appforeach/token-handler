using AppForeach.TokenHandler.Caching;
namespace AppForeach.TokenHandler.Sessions;

/// <summary>Stores protected authentication ticket bytes by token session ID.</summary>
public interface ITicketStorageService
{
    Task StoreAsync(string sessionId, byte[] ticket, DateTimeOffset? expiresAt, CancellationToken cancellationToken = default);
    Task<byte[]?> GetAsync(string sessionId, CancellationToken cancellationToken = default);
    Task RemoveAsync(string sessionId, CancellationToken cancellationToken = default);
}

public sealed class TicketStorageService(ICacheService cache) : ITicketStorageService
{
    internal const string TicketCacheKeyPrefix = "token-handler:ticket:";

    public async Task StoreAsync(string sessionId, byte[] ticket, DateTimeOffset? expiresAt, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(ticket);
        await cache.SetBytesAsync(GetKey(sessionId), ticket, expiresAt, cancellationToken);
    }

    public async Task<byte[]?> GetAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        return await cache.GetBytesAsync(GetKey(sessionId), cancellationToken);
    }

    public async Task RemoveAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        await cache.RemoveBytesAsync(GetKey(sessionId), cancellationToken);
    }

    private static string GetKey(string sessionId) => TicketCacheKeyPrefix + sessionId;
}

