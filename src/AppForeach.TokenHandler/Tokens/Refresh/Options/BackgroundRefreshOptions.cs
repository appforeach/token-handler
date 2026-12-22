namespace AppForeach.TokenHandler.Tokens.Refresh.Options;

public class BackgroundRefreshOptions
{
    public bool Enabled { get; set; }
    public TimeSpan PollingIntervalInMinutes { get; set; } = TimeSpan.FromMinutes(1);
}
