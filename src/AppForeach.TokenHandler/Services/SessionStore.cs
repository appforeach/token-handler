using AppForeach.TokenHandler.Extensions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace AppForeach.TokenHandler.Services;

/// <summary>Stores authentication tickets under the token handler session identifier.</summary>
public sealed class SessionStore(ITokenStorageService tokenStorage) : ITicketStore
{
    //TODO: Cookie not encrypted use IDataProtecter here

    public async Task<string> StoreAsync(AuthenticationTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        var sessionId = ticket.GetSessionId();
        await WriteTicketAsync(sessionId, ticket);
        return sessionId;
    }

    public async Task<AuthenticationTicket?> RetrieveAsync(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var serializedTicket = await tokenStorage.GetTicketAsync(key);
        return serializedTicket is null ? null : TicketSerializer.Default.Deserialize(serializedTicket);
    }

    public Task RenewAsync(string key, AuthenticationTicket ticket)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(ticket);
        var sessionId = ticket.GetSessionId();
        if (!string.Equals(sessionId, key, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The renewed authentication ticket has a different token session ID.");
        }

        return WriteTicketAsync(key, ticket);
    }

    public Task RemoveAsync(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return tokenStorage.RemoveAsync(key);
    }

    private Task WriteTicketAsync(string sessionId, AuthenticationTicket ticket)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        var serializedTicket = TicketSerializer.Default.Serialize(ticket);
        return tokenStorage.StoreTicketAsync(sessionId, serializedTicket, ticket.Properties.ExpiresUtc);
    }
}
