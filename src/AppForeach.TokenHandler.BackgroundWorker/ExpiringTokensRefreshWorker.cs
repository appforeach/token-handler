using AppForeach.TokenHandler.BackgroundWorker.Options;
using AppForeach.TokenHandler.Services.Expiring_Sessions_Refresh;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.BackgroundWorker;

public class ExpiringTokensRefreshWorker(
    IExpiringTokensRefreshService expiringSessionsRefreshService,
    IOptions<ExpiringTokensRefreshWorkerOptions> options) : BackgroundService
{
    // Validated here rather than in ExecuteAsync: since .NET 10, BackgroundService runs
    // all of ExecuteAsync as a background task, so exceptions there no longer fail StartAsync.
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        if (options.Value.PollingIntervalInMinutes <= TimeSpan.Zero)
        {
            throw new InvalidOperationException($"{nameof(ExpiringTokensRefreshWorker)}:PollingInterval must be greater than zero.");
        }

        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await expiringSessionsRefreshService.HandleAsync(stoppingToken);
            await Task.Delay(options.Value.PollingIntervalInMinutes, stoppingToken);
        }
    }
}
