using AppForeach.TokenHandler.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Tokens.Refresh;

internal sealed class BackgroundTokenRefreshHostedService(
    IBackgroundTokenRefreshService backgroundTokenRefreshService,
    IOptions<TokenHandlerOptions> options,
    IDateTimeProvider dateTimeProvider) : BackgroundService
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
        while (!stoppingToken.IsCancellationRequested)
        {
            await backgroundTokenRefreshService.HandleAsync(stoppingToken);
            await dateTimeProvider.DelayAsync(PollingInterval, stoppingToken);
        }
    }
}
