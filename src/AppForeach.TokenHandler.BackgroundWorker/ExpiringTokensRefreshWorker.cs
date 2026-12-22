using AppForeach.TokenHandler.Tokens.Refresh;
using AppForeach.TokenHandler.BackgroundWorker.Options;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.BackgroundWorker;

public class ExpiringTokensRefreshWorker(
    IBackgroundTokenRefreshService backgroundTokenRefreshService,
    IOptions<ExpiringTokensRefreshWorkerOptions> options) : PeriodicTokenRefreshService(backgroundTokenRefreshService)
{
    protected override TimeSpan PollingInterval => options.Value.PollingIntervalInMinutes;
}
