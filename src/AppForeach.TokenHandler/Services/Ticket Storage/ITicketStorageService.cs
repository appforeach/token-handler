namespace AppForeach.TokenHandler.Services;

/// <summary>Stores protected authentication ticket bytes by token session ID.</summary>
public interface ITicketStorageService
{
    Task StoreAsync(string sessionId, byte[] ticket, DateTimeOffset? expiresAt, CancellationToken cancellationToken = default);
    Task<byte[]?> GetAsync(string sessionId, CancellationToken cancellationToken = default);
    Task RemoveAsync(string sessionId, CancellationToken cancellationToken = default);
}
