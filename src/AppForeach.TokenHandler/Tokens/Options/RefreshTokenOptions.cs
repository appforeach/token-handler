namespace AppForeach.TokenHandler.Tokens.Options;

public class RefreshTokenOptions
{
    /// <summary>Maximum session lifetime from login, including refreshed tokens. Zero disables the limit.</summary>
    public TimeSpan AbsoluteExpirationInMinutes { get; set; } = TimeSpan.Zero;
}
