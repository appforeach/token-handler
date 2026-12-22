using AppForeach.TokenHandler.Sessions.Extensions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;

namespace AppForeach.TokenHandler.Sessions;

/// <summary>Stores authentication tickets under the token handler session identifier.</summary>
public sealed class SessionStore(ITicketStorageService ticketStorage, ISessionService sessionService, IDataProtectionProvider dataProtectionProvider) : ITicketStore
{
    private readonly IDataProtector _ticketProtector = dataProtectionProvider.CreateProtector("AppForeach.TokenHandler.SessionStore.v1");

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
        var storedTicket = await ticketStorage.GetAsync(key);
        if (storedTicket is null)
            return null;

        try
        {
            var serializedTicket = _ticketProtector.CreateProtector(key).Unprotect(storedTicket);
            return TicketSerializer.Default.Deserialize(serializedTicket);
        }
        catch (Exception exception) when (exception is CryptographicException or IOException or ArgumentException or FormatException)
        {
            return null;
        }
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
        return sessionService.RemoveAsync(key);
    }

    private Task WriteTicketAsync(string sessionId, AuthenticationTicket ticket)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        var serializedTicket = TicketSerializer.Default.Serialize(ticket);
        var protectedTicket = _ticketProtector.CreateProtector(sessionId).Protect(serializedTicket);
        return ticketStorage.StoreAsync(sessionId, protectedTicket, ticket.Properties.ExpiresUtc);
    }
}
