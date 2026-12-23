using AppForeach.TokenHandler.Tests.e2e.Tokens.Refresh;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace AppForeach.TokenHandler.Tests.e2e.Sessions;

[Trait("Category", "E2E")]
public sealed class SessionPersistenceTests(BrowserFixture browser, ITestOutputHelper output) : IClassFixture<BrowserFixture>
{
    [Fact]
    public Task Session_SurvivesBrowserReloadAndBffRestart() =>
        browser.RunAsync(nameof(Session_SurvivesBrowserReloadAndBffRestart), output, async context =>
        {
            var sessionId = await context.LoginAsync();
            var originalCookie = (await context.Context.CookiesAsync()).Single(cookie => cookie.Name == "session-id");
            await AssertProtectedEndpointsAsync(context, 200);
            (await context.Sessions.ReadTokenResponseAsync(sessionId)).ShouldNotBeNull();
            (await context.Sessions.ReadTicketAsync(sessionId)).ShouldNotBeNull();

            await context.Page.ReloadAsync();
            await AssertProtectedEndpointsAsync(context, 200);
            (await context.Sessions.ReadSessionIdsAsync()).ShouldContain(sessionId);
            (await context.Sessions.ReadTokenResponseAsync(sessionId)).ShouldNotBeNull();
            (await context.Sessions.ReadTicketAsync(sessionId)).ShouldNotBeNull();

            await ComposeStack.RestartYarpAsync(browser, output);

            var existingCookie = (await context.Context.CookiesAsync()).Single(cookie => cookie.Name == "session-id");
            string.Equals(existingCookie.Value, originalCookie.Value, StringComparison.Ordinal).ShouldBeTrue();
            await AssertProtectedEndpointsAsync(context, 200);
            (await context.Sessions.ReadSessionIdsAsync()).ShouldContain(sessionId);
            (await context.Sessions.ReadTokenResponseAsync(sessionId)).ShouldNotBeNull();
            (await context.Sessions.ReadTicketAsync(sessionId)).ShouldNotBeNull();
        });

    [Fact]
    public Task InvalidCookie_RejectsBothProtectedEndpoints() =>
        browser.RunAsync(nameof(InvalidCookie_RejectsBothProtectedEndpoints), output, async context =>
        {
            await context.Context.AddCookiesAsync([new Cookie
            {
                Name = "session-id",
                Value = "invalid-session-cookie",
                Url = context.FrontendUrl,
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteAttribute.Lax
            }]);
            await AssertProtectedEndpointsAsync(context, 401);
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task MissingSessionRecord_RejectsBothProtectedEndpoints(bool missingTicket) =>
        browser.RunAsync(missingTicket ? "MissingTicket_RejectsBothProtectedEndpoints" : "MissingToken_RejectsBothProtectedEndpoints", output, async context =>
        {
            using var clock = new TimeMachineClient();
            Exception? failure = null;
            try
            {
                await clock.WaitForReadyAsync();
                var initial = await clock.ResetAsync();
                await clock.SetAsync(initial.UtcNow);
                await clock.WaitForDelayAsync(TimeSpan.FromMilliseconds(browser.TimeoutMs));

                var sessionId = await context.LoginAsync();
                await AssertProtectedEndpointsAsync(context, 200);
                (await context.Sessions.ReadTicketAsync(sessionId)).ShouldNotBeNull();
                (await context.Sessions.ReadTokenResponseAsync(sessionId)).ShouldNotBeNull();

                await context.Sessions.RemoveRecordAsync(sessionId, missingTicket);
                if (missingTicket)
                {
                    (await context.Sessions.ReadTicketAsync(sessionId)).ShouldBeNull();
                    (await context.Sessions.ReadTokenResponseAsync(sessionId)).ShouldNotBeNull();
                }
                else
                {
                    (await context.Sessions.ReadTokenResponseAsync(sessionId)).ShouldBeNull();
                    (await context.Sessions.ReadTicketAsync(sessionId)).ShouldNotBeNull();
                }

                await AssertProtectedEndpointsAsync(context, 401);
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
                    (await clock.ResetAsync()).IsOverridden.ShouldBeFalse();
                }
                catch (Exception exception) when (failure is not null)
                {
                    output.WriteLine($"TimeMachine reset failed: {exception.Message}");
                }
            }
        });

    private static async Task AssertProtectedEndpointsAsync(BrowserScenario context, int expectedStatus)
    {
        var profile = await context.ClickForResponseAsync("#userinfo-button", "gateway/TokenHandler/userinfo");
        profile.Status.ShouldBe(expectedStatus);
        profile.Request.RedirectedFrom.ShouldBeNull();
        profile.Request.RedirectedTo.ShouldBeNull();
        var api = await context.ClickForResponseAsync("#bff-api-button", "gateway/weatherforecast");
        api.Status.ShouldBe(expectedStatus);
        api.Request.RedirectedFrom.ShouldBeNull();
        api.Request.RedirectedTo.ShouldBeNull();
        context.Page.Url.ShouldBe(context.FrontendUrl);
    }
}
