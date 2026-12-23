using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using Xunit.Abstractions;

namespace AppForeach.TokenHandler.Tests.e2e.Tokens.Refresh;

[Trait("Category", "E2E")]
public sealed class BackgroundTokenRefreshTests(BrowserFixture browser, ITestOutputHelper output) : IClassFixture<BrowserFixture>
{
    [Fact]
    public Task AccessToken_EnteringRefreshWindow_IsRefreshedByHostedWorker() =>
        browser.RunAsync(nameof(AccessToken_EnteringRefreshWindow_IsRefreshedByHostedWorker), output, async context =>
        {
            using var clock = new TimeMachineClient();
            using var sessions = new RedisSessionReader();
            var timeout = TimeSpan.FromMilliseconds(browser.TimeoutMs);
            var refreshWindow = ReadRefreshWindow();
            Exception? failure = null;

            try
            {
                await clock.WaitForReadyAsync();
                var reset = await clock.ResetAsync();
                var initial = await clock.SetAsync(reset.UtcNow);
                initial.IsOverridden.ShouldBeTrue();
                initial.UtcNow.ShouldBe(reset.UtcNow);
                var earlyPoll = await clock.WaitForDelayAsync(timeout);
                var existingSessions = await sessions.ReadSessionIdsAsync();

                await context.LoginAsync();

                var newSessions = (await sessions.ReadSessionIdsAsync()).Except(existingSessions, StringComparer.Ordinal).ToArray();
                newSessions.Length.ShouldBe(1, "Expected exactly one new session from the browser login. Avoid concurrent logins on the E2E stack.");
                var sessionId = newSessions[0];
                var originalToken = await sessions.ReadAccessTokenAsync(sessionId);
                string.IsNullOrWhiteSpace(originalToken).ShouldBeFalse("The new session must contain an access token.");
                var expiration = ReadExpiration(originalToken!);
                var threshold = expiration.Subtract(refreshWindow);

                earlyPoll.ShouldBeLessThan(threshold, "Configure a polling interval and refresh window that allow an early poll before token refresh.");
                await clock.SetAsync(earlyPoll);
                var nextPoll = await clock.WaitForDelayAsync(timeout, earlyPoll);
                var earlyToken = await sessions.ReadAccessTokenAsync(sessionId);
                string.Equals(earlyToken, originalToken, StringComparison.Ordinal).ShouldBeTrue("The early poll must retain the original access token.");

                var refreshTime = nextPoll > threshold ? nextPoll : threshold;
                refreshTime.ShouldBeLessThan(expiration, "The next poll must fit inside the initial access token's refresh window.");
                await clock.SetAsync(refreshTime);
                await sessions.WaitForChangedAccessTokenAsync(sessionId, originalToken!, timeout);
                await clock.WaitForDelayAsync(timeout, nextPoll);

                var apiResponse = await context.ClickForResponseAsync("#bff-api-button", "gateway/weatherforecast");
                apiResponse.Status.ShouldBe(200);
            }
            catch (Exception exception)
            {
                failure = exception;
                throw;
            }
            finally
            {
                try
                {
                    var state = await clock.ResetAsync();
                    state.IsOverridden.ShouldBeFalse("TimeMachine must return to system time after the E2E scenario.");
                    (await clock.GetAsync()).IsOverridden.ShouldBeFalse();
                }
                catch (Exception exception) when (failure is not null)
                {
                    output.WriteLine($"TimeMachine reset failed: {exception.Message}");
                }
            }
        });

    private static TimeSpan ReadRefreshWindow()
    {
        const string setting = "TokenHandler__AccessTokenOptions__RefreshBeforeExpirationInMinutes";
        var value = Environment.GetEnvironmentVariable(setting) ?? "00:01:00";
        if (!TimeSpan.TryParseExact(value, "c", CultureInfo.InvariantCulture, out var window) || window <= TimeSpan.Zero)
            throw new InvalidOperationException($"{setting} must specify the positive refresh window configured on Poc.Yarp.");
        return window;
    }

    private static DateTimeOffset ReadExpiration(string accessToken)
    {
        try
        {
            return new DateTimeOffset(new JwtSecurityTokenHandler().ReadJwtToken(accessToken).ValidTo);
        }
        catch (ArgumentException)
        {
            throw new InvalidOperationException("The session access token is not a readable JWT.");
        }
    }
}
