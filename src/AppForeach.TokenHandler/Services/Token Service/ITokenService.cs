using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace AppForeach.TokenHandler.Services;

public interface ITokenService
{
    Task<string> CreateSession(OpenIdConnectMessage tokenResponse, CancellationToken cancellationToken = default);
    Task<OpenIdConnectMessage?> GetAsync(string sessionId, CancellationToken cancellationToken = default);
}
