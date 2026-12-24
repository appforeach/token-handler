using AppForeach.TokenHandler.Sessions.Extensions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;

namespace AppForeach.TokenHandler.Sessions;

/// <summary>Stores authentication tickets under the token handler session identifier.</summary>
public sealed class SessionStore(
    ITicketStorageService ticketStorage,
    ISessionService sessionService,
    IDataProtectionProvider dataProtectionProvider,
    ISessionLockService sessionLocks,
    ITokenStorageService? tokenStorage = null) : ITicketStore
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

        return WriteTicketAsync(key, ticket, renewing: true);
    }

    public async Task RemoveAsync(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        await using var sessionLock = await sessionLocks.AcquireLockAsync(key);
        await sessionService.RemoveAsync(key, sessionLock.CancellationToken);
        sessionLock.CancellationToken.ThrowIfCancellationRequested();
    }

    private async Task WriteTicketAsync(string sessionId, AuthenticationTicket ticket, bool renewing = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        await using var sessionLock = renewing
            ? await sessionLocks.TryAcquireLockAsync(sessionId)
            : await sessionLocks.AcquireLockAsync(sessionId);
        if (sessionLock is null)
            return;

        var lockToken = sessionLock.CancellationToken;
        // Cookie sliding renewal may complete after a concurrent session expiration or logout.
        if (tokenStorage is not null && await tokenStorage.GetAsync(sessionId, lockToken) is null)
            return;

        var serializedTicket = TicketSerializer.Default.Serialize(ticket);
        var protectedTicket = _ticketProtector.CreateProtector(sessionId).Protect(serializedTicket);
        await ticketStorage.StoreAsync(sessionId, protectedTicket, ticket.Properties.ExpiresUtc, lockToken);
        lockToken.ThrowIfCancellationRequested();
    }
}
