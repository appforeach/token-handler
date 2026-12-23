using System.IdentityModel.Tokens.Jwt;
using Xunit.Abstractions;

namespace AppForeach.TokenHandler.Tests.e2e.Tokens.Refresh;

[Trait("Category", "E2E")]
public sealed class BackgroundTokenRefreshTests(BrowserFixture browser, ITestOutputHelper output) : IClassFixture<BrowserFixture>
{
    [Fact]
    public async Task AccessToken_EnteringRefreshWindow_IsRefreshedByHostedWorker()
    {
        await browser.RunAsync(nameof(AccessToken_EnteringRefreshWindow_IsRefreshedByHostedWorker), output, async context =>
        {
            using var clock = new TimeMachineClient();
            var sessions = context.Sessions;
            var timeout = TimeSpan.FromMilliseconds(browser.TimeoutMs);
            var refreshWindow = TimeSpan.FromMinutes(5);
            Exception? failure = null;

            try
            {
                await clock.WaitForReadyAsync();
                var reset = await clock.ResetAsync();
                var initial = await clock.SetAsync(reset.UtcNow);
                initial.IsOverridden.ShouldBeTrue();
                initial.UtcNow.ShouldBe(reset.UtcNow);
                var earlyPoll = await clock.WaitForDelayAsync(timeout);
                var sessionId = await context.LoginAsync();
                var originalResponse = await sessions.ReadTokenResponseAsync(sessionId);
                originalResponse.ShouldNotBeNull();
                (await sessions.ReadTicketAsync(sessionId)).ShouldNotBeNull();
                string.IsNullOrWhiteSpace(originalResponse.RefreshToken).ShouldBeFalse();
                string.IsNullOrWhiteSpace(originalResponse.IdToken).ShouldBeFalse();
                var originalToken = originalResponse.AccessToken;
                string.IsNullOrWhiteSpace(originalToken).ShouldBeFalse("The new session must contain an access token.");
                var expiration = ReadExpiration(originalToken!);
                var threshold = expiration.Subtract(refreshWindow);

                earlyPoll.ShouldBeLessThan(threshold, "The initial poll should be outside the sample's five-minute refresh window.");
                await clock.SetAsync(earlyPoll);
                var nextPoll = await clock.WaitForDelayAsync(timeout, earlyPoll);
                var earlyToken = await sessions.ReadAccessTokenAsync(sessionId);
                string.Equals(earlyToken, originalToken, StringComparison.Ordinal).ShouldBeTrue("The early poll must retain the original access token.");

                var refreshTime = nextPoll > threshold ? nextPoll : threshold;
                refreshTime.ShouldBeLessThan(expiration, "The next poll must fit inside the initial access token's refresh window.");
                await clock.SetAsync(refreshTime);
                await sessions.WaitForChangedAccessTokenAsync(sessionId, originalToken!, timeout);
                await clock.WaitForDelayAsync(timeout, nextPoll);
                var refreshed = await sessions.ReadTokenResponseAsync(sessionId);
                refreshed.ShouldNotBeNull();
                string.IsNullOrWhiteSpace(refreshed.AccessToken).ShouldBeFalse();
                string.Equals(refreshed.AccessToken, originalToken, StringComparison.Ordinal).ShouldBeFalse();
                string.IsNullOrWhiteSpace(refreshed.RefreshToken).ShouldBeFalse();
                string.IsNullOrWhiteSpace(refreshed.IdToken).ShouldBeFalse();
                (await sessions.ReadSessionIdsAsync()).ShouldContain(sessionId);
                (await sessions.ReadTicketAsync(sessionId)).ShouldNotBeNull();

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
