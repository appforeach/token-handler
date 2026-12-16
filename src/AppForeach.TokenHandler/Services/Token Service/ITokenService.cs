namespace AppForeach.TokenHandler.Services;

public interface ITokenService
{
    Task<string?> GetAccessToken(string sessionId, CancellationToken cancellationToken = default);
}
