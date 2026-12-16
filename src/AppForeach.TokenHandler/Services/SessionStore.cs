using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace AppForeach.TokenHandler.Services;

/// <summary>Stores authentication tickets under the token handler session identifier.</summary>
public sealed class SessionStore(ITokenService tokenService) : ITicketStore
{
    //TODO: Cookie not encrypted use IDataProtecter here

    public const string SessionIdClaimType = "token_handler_session_id";

    public async Task<string> StoreAsync(AuthenticationTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        var sessionId = GetSessionId(ticket);
        await tokenService.StoreTicketAsync(sessionId, ticket);
        return sessionId;
    }

    public async Task<AuthenticationTicket?> RetrieveAsync(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return await tokenService.GetTicketAsync(key);
    }

    public Task RenewAsync(string key, AuthenticationTicket ticket)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(ticket);
        var sessionId = GetSessionId(ticket);
        if (!string.Equals(sessionId, key, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The renewed authentication ticket has a different token session ID.");
        }

        return tokenService.StoreTicketAsync(key, ticket);
    }

    public Task RemoveAsync(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return tokenService.RemoveSessionAsync(key);
    }

    private static string GetSessionId(AuthenticationTicket ticket) =>
        ticket.Principal.FindFirst(SessionIdClaimType)?.Value
        ?? throw new InvalidOperationException($"The authentication ticket is missing the '{SessionIdClaimType}' claim.");
}
