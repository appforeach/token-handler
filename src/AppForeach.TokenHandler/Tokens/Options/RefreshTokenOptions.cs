namespace AppForeach.TokenHandler.Tokens.Options;

public class RefreshTokenOptions
{
    // TODO: Implement absolute refresh-token expiration behavior.
    public TimeSpan AbsoluteExpirationInMinutes { get; set; } = TimeSpan.Zero;
}
