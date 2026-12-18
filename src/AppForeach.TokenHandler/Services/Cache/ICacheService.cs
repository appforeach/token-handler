using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace AppForeach.TokenHandler.Services;

public interface ICacheService
{
    ValueTask<T?> GetOrDefaultAsync<T>(string key, T? defaultValue = default, CancellationToken cancellationToken = default);
    ValueTask SetAsync<T>(string key, T value, CancellationToken cancellationToken = default);
    ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default);
    Task<byte[]?> GetBytesAsync(string key, CancellationToken cancellationToken = default);
    Task SetBytesAsync(string key, byte[] value, DateTimeOffset? expiresAt = null, CancellationToken cancellationToken = default);
    Task RemoveBytesAsync(string key, CancellationToken cancellationToken = default);
}
