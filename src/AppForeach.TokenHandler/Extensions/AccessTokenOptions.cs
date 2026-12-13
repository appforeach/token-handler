namespace AppForeach.TokenHandler.Extensions;

public class AccessTokenOptions
{
    public TimeSpan RefreshBeforeExpirationInMinutes { get; set; } = TimeSpan.FromMinutes(5);
}
