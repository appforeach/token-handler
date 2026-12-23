using System.Net;
using System.Net.Http.Json;

namespace AppForeach.TokenHandler.Tests.e2e.Tokens.Refresh;

internal sealed class TimeMachineClient : IDisposable
{
    private readonly HttpClient _client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
    })
    {
        BaseAddress = BrowserFixture.ReadUrl("E2E_BFF_URL", "https://localhost:5198/"),
        Timeout = TimeSpan.FromSeconds(3)
    };

    public async Task<ClockState> WaitForReadyAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(BrowserFixture.ReadSeconds("E2E_READY_TIMEOUT_SECONDS", 60)));
        string? lastFailure = null;
        try
        {
            while (true)
            {
                try
                {
                    return await GetAsync(deadline.Token);
                }
                catch (HttpRequestException exception) when (exception.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound)
                {
                    throw new InvalidOperationException($"TimeMachine is unavailable at {_client.BaseAddress}. Start YARP with TimeMachine__Enabled=true.", exception);
                }
                catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
                {
                    lastFailure = exception.Message;
                }

                await Task.Delay(250, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            throw new System.TimeoutException($"TimeMachine at {_client.BaseAddress} did not become ready: {lastFailure}. Start YARP with TimeMachine__Enabled=true.");
        }
    }

    public async Task<ClockState> GetAsync(CancellationToken cancellationToken = default)
    {
        using var response = await _client.GetAsync("TimeMachine/time", cancellationToken);
        return await ReadStateAsync(response, cancellationToken);
    }

    public async Task<ClockState> SetAsync(DateTimeOffset utcNow)
    {
        using var response = await _client.PutAsJsonAsync("TimeMachine/time", new { utcNow });
        return await ReadStateAsync(response);
    }

    public async Task<ClockState> ResetAsync()
    {
        using var response = await _client.DeleteAsync("TimeMachine/time");
        return await ReadStateAsync(response);
    }

    public async Task<DateTimeOffset> WaitForDelayAsync(TimeSpan timeout, DateTimeOffset? previousDeadline = null)
    {
        using var deadline = new CancellationTokenSource(timeout);
        try
        {
            while (true)
            {
                var state = await GetAsync(deadline.Token);
                if (state.IsOverridden && state.NextDelayDueUtc is { } due &&
                    (previousDeadline is null || due > previousDeadline))
                {
                    return due;
                }

                await Task.Delay(50, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            throw new System.TimeoutException("The hosted refresh scheduler did not begin its next polling delay in time.");
        }
    }

    private static async Task<ClockState> ReadStateAsync(HttpResponseMessage response, CancellationToken cancellationToken = default)
    {
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ClockState>(cancellationToken)
            ?? throw new InvalidOperationException("TimeMachine returned an empty clock state.");
    }

    public void Dispose() => _client.Dispose();
}

internal sealed record ClockState(DateTimeOffset UtcNow, bool IsOverridden, DateTimeOffset? NextDelayDueUtc);
