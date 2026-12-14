using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.AspNetCore.Authentication;

namespace AppForeach.TokenHandler.Services;

public interface ITokenService
{
    Task<string> CreateSession(OpenIdConnectMessage tokenResponse, CancellationToken cancellationToken = default);
    Task<string?> GetAccessToken(string sessionId, CancellationToken cancellationToken = default);
    Task StoreTicketAsync(string sessionId, AuthenticationTicket ticket, CancellationToken cancellationToken = default);
    ValueTask<AuthenticationTicket?> GetTicketAsync(string sessionId, CancellationToken cancellationToken = default);
    Task RemoveSessionAsync(string sessionId, CancellationToken cancellationToken = default);
}
