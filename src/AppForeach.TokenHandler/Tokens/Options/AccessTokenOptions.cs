namespace AppForeach.TokenHandler.Tokens.Options;

public class AccessTokenOptions
{
    public TimeSpan RefreshBeforeExpirationInMinutes { get; set; } = TimeSpan.FromMinutes(5);
}
