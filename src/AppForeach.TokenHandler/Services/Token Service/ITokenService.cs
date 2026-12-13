using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace AppForeach.TokenHandler.Services;

public interface ITokenService
{
    Task<OpenIdConnectMessage?> GetAsync(string sessionId, CancellationToken cancellationToken = default);
}
