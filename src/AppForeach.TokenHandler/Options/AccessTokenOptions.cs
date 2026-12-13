namespace AppForeach.TokenHandler.Options;

public class AccessTokenOptions
{
    public TimeSpan RefreshBeforeExpirationInMinutes { get; set; } = TimeSpan.FromMinutes(5);
}
