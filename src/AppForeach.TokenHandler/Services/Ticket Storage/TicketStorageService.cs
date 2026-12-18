namespace AppForeach.TokenHandler.Services;

public sealed class TicketStorageService(ICacheService cache) : ITicketStorageService
{
    internal const string TicketCacheKeyPrefix = "token-handler:ticket:";

    public Task StoreAsync(string sessionId, byte[] ticket, DateTimeOffset? expiresAt, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(ticket);
        return cache.SetBytesAsync(GetKey(sessionId), ticket, expiresAt, cancellationToken);
    }

    public Task<byte[]?> GetAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        return cache.GetBytesAsync(GetKey(sessionId), cancellationToken);
    }

    public Task RemoveAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        return cache.RemoveBytesAsync(GetKey(sessionId), cancellationToken);
    }

    private static string GetKey(string sessionId) => TicketCacheKeyPrefix + sessionId;
}
