using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace AppForeach.TokenHandler.Services;

public interface ITokenService
{
    Task<string> CreateSession(OpenIdConnectMessage tokenResponse, CancellationToken cancellationToken = default);
    Task<string?> GetAccessToken(string sessionId, CancellationToken cancellationToken = default);
}
