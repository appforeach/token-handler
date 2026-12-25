using AppForeach.TokenHandler.Logging;
using Microsoft.Extensions.Logging;
using AppForeach.TokenHandler.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Tokens.Refresh;

internal sealed class BackgroundTokenRefreshHostedService(
    IBackgroundTokenRefreshService backgroundTokenRefreshService,
    IOptions<TokenHandlerOptions> options,
    IDateTimeProvider dateTimeProvider, 
    ILogger<BackgroundTokenRefreshHostedService> logger) : BackgroundService
{
    private TimeSpan PollingInterval => options.Value.BackgroundRefreshOptions.PollingIntervalInMinutes;

    // Validate before ExecuteAsync so invalid configuration fails host startup on .NET 10.
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        if (PollingInterval <= TimeSpan.Zero)
        {
            throw new InvalidOperationException($"{nameof(BackgroundTokenRefreshHostedService)}:PollingInterval must be greater than zero.");
        }

        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation(TokenHandlerEventIds.WorkerStarted, "Refresh worker started {PollingInterval}", PollingInterval);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await backgroundTokenRefreshService.HandleAsync(stoppingToken);
                await dateTimeProvider.DelayAsync(PollingInterval, stoppingToken);
            }
        }
        finally
        {
            if (stoppingToken.IsCancellationRequested)
                logger.LogInformation(TokenHandlerEventIds.WorkerStopped, "Refresh worker stopped.");
        }
    }
}
