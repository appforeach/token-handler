using AppForeach.TokenHandler.Configuration.Options;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Tokens.Refresh;

internal sealed class BackgroundTokenRefreshHostedService(
    IBackgroundTokenRefreshService backgroundTokenRefreshService,
    IOptions<TokenHandlerOptions> options) : PeriodicTokenRefreshService(backgroundTokenRefreshService)
{
    protected override TimeSpan PollingInterval => options.Value.BackgroundRefreshOptions.PollingIntervalInMinutes;
}
