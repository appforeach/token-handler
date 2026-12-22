namespace AppForeach.TokenHandler.BackgroundWorker.Options;

public class ExpiringTokensRefreshWorkerOptions
{
    public const string SectionName = "ExpiringTokensRefreshWorker";

    public bool Enabled { get; set; }
    public TimeSpan PollingIntervalInMinutes { get; set; } = TimeSpan.FromMinutes(1);
    public TimeSpan RefreshBeforeExpirationInMinutes { get; set; } = TimeSpan.FromMinutes(5);
    public TimeSpan AbsoluteExpirationInMinutes { get; set; } = TimeSpan.Zero;
}
