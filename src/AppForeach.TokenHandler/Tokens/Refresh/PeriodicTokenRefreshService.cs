using Microsoft.Extensions.Hosting;

namespace AppForeach.TokenHandler.Tokens.Refresh;

public abstract class PeriodicTokenRefreshService(
    IBackgroundTokenRefreshService backgroundTokenRefreshService) : BackgroundService
{
    protected abstract TimeSpan PollingInterval { get; }

    // Validate before ExecuteAsync so invalid configuration fails host startup on .NET 10.
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        if (PollingInterval <= TimeSpan.Zero)
        {
            throw new InvalidOperationException($"{GetType().Name}:PollingInterval must be greater than zero.");
        }

        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await backgroundTokenRefreshService.HandleAsync(stoppingToken);
            await Task.Delay(PollingInterval, stoppingToken);
        }
    }
}
