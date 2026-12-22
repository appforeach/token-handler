namespace AppForeach.TokenHandler.Sessions;

/// <summary>Coordinates removal of a session's ticket, token response, and session index entry.</summary>
public interface ISessionService
{
    Task RemoveAsync(string sessionId, CancellationToken cancellationToken = default);
}

internal sealed class SessionService(ITokenStorageService tokens, ITicketStorageService tickets) : ISessionService
{
    public async Task RemoveAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        await tickets.RemoveAsync(sessionId, cancellationToken);
        await tokens.RemoveAsync(sessionId, cancellationToken);
    }
}
