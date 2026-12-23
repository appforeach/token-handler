using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace AppForeach.TokenHandler.Tests.e2e.Sessions;

[Trait("Category", "E2E")]
public sealed class LifecycleTests(BrowserFixture browser, ITestOutputHelper output) : IClassFixture<BrowserFixture>
{
    [Fact]
    public Task Login_ReturnsToFrontendWithSession() => RunAsync(nameof(Login_ReturnsToFrontendWithSession), async context =>
    {
        var sessionId = await context.LoginAsync();

        context.Page.Url.ShouldBe(context.FrontendUrl);
        var cookie = (await context.Context.CookiesAsync()).Single(item => item.Name == "session-id");
        cookie.Value.ShouldNotBeNullOrWhiteSpace();
        cookie.Secure.ShouldBeTrue();
        cookie.HttpOnly.ShouldBeTrue();
        cookie.SameSite.ShouldBe(SameSiteAttribute.Lax);
        (await context.Sessions.ReadSessionIdsAsync()).ShouldContain(sessionId);
        var ticket = await context.Sessions.ReadTicketAsync(sessionId);
        (ticket is { Length: > 0 }).ShouldBeTrue("Login must persist the authentication ticket.");
        TicketSerializer.Default.Deserialize(ticket!).ShouldBeNull("The Redis ticket must be protected.");
        var tokens = await context.Sessions.ReadTokenResponseAsync(sessionId);
        tokens.ShouldNotBeNull();
        var tokenValues = new[] { tokens.AccessToken, tokens.RefreshToken, tokens.IdToken };
        tokenValues.All(value => !string.IsNullOrWhiteSpace(value)).ShouldBeTrue("Login must persist access, refresh and ID tokens.");
        var cookies = await context.Context.CookiesAsync();
        var browserStorage = await context.Page.EvaluateAsync<string>("() => JSON.stringify({cookies: document.cookie, local: Object.entries(localStorage), session: Object.entries(sessionStorage)})");
        tokenValues.Any(value => cookies.Any(item => item.Value.Contains(value!, StringComparison.Ordinal)) ||
            browserStorage.Contains(value!, StringComparison.Ordinal)).ShouldBeFalse("Server-side tokens must stay out of browser storage.");
        await WaitForFrontendControlsAsync(context.Page);

        var response = await context.ClickForResponseAsync("#userinfo-button", "gateway/TokenHandler/userinfo");
        response.Status.ShouldBe(200);
        var profile = await response.JsonAsync();
        profile.ShouldNotBeNull();
        profile.Value.GetProperty("preferred_username").GetString().ShouldBe("test");
        profile.Value.GetProperty("email").GetString().ShouldBe("test@example.com");
    });

    [Fact]
    public Task UserInfo_WithoutLogin_ReturnsUnauthorized() => RunAsync(nameof(UserInfo_WithoutLogin_ReturnsUnauthorized), async context =>
    {
        (await context.Context.CookiesAsync()).ShouldBeEmpty();

        var response = await context.ClickForResponseAsync("#userinfo-button", "gateway/TokenHandler/userinfo");

        response.Status.ShouldBe(401);
        // Cookie authentication can retain Location on a 401 without redirecting.
        response.Request.RedirectedFrom.ShouldBeNull();
        response.Request.RedirectedTo.ShouldBeNull();
        context.Page.Url.ShouldBe(context.FrontendUrl);
        var text = await context.WaitForResultAsync("#userinfo-result", value => value.Length > 0);
        text.ShouldBe("No active session. Please log in first.");
    });

    [Fact]
    public Task UserInfo_WithLogin_ReturnsProfile() => RunAsync(nameof(UserInfo_WithLogin_ReturnsProfile), async context =>
    {
        var sessionId = await context.LoginAsync();

        var response = await context.ClickForResponseAsync("#userinfo-button", "gateway/TokenHandler/userinfo");

        response.Status.ShouldBe(200);
        var profile = await response.JsonAsync();
        profile.ShouldNotBeNull();
        profile.Value.GetProperty("preferred_username").GetString().ShouldBe("test");
        profile.Value.GetProperty("email").GetString().ShouldBe("test@example.com");
        response.Headers["cache-control"].ShouldContain("no-store", Case.Sensitive);
        var roles = profile.Value.GetProperty("roles").EnumerateArray().Select(role => role.GetString()).ToArray();
        roles.ShouldContain("user");
        roles.ShouldNotContain("admin");
        var text = await context.WaitForResultAsync("#userinfo-result", value => value.StartsWith('{'));
        using var displayed = JsonDocument.Parse(text);
        displayed.RootElement.GetProperty("preferred_username").GetString().ShouldBe("test");
        displayed.RootElement.GetProperty("email").GetString().ShouldBe("test@example.com");
        JsonElement.DeepEquals(displayed.RootElement.GetProperty("roles"), profile.Value.GetProperty("roles")).ShouldBeTrue();
        await AssertSessionPersistedAsync(context, sessionId);
    });

    [Fact]
    public Task BffApi_WithoutLogin_ReturnsUnauthorized() => RunAsync(nameof(BffApi_WithoutLogin_ReturnsUnauthorized), async context =>
    {
        (await context.Context.CookiesAsync()).ShouldBeEmpty();

        var response = await context.ClickForResponseAsync("#bff-api-button", "gateway/weatherforecast");

        response.Status.ShouldBe(401);
        response.Request.RedirectedFrom.ShouldBeNull();
        response.Request.RedirectedTo.ShouldBeNull();
        context.Page.Url.ShouldBe(context.FrontendUrl);
        var text = await context.WaitForResultAsync("#bff-api-result", value => value.Length > 0);
        text.ShouldBe("Weather API call failed.");
    });

    [Fact]
    public Task BffApi_WithLogin_ReturnsWeather() => RunAsync(nameof(BffApi_WithLogin_ReturnsWeather), async context =>
    {
        var sessionId = await context.LoginAsync();

        var response = await context.ClickForResponseAsync("#bff-api-button", "gateway/weatherforecast");

        response.Status.ShouldBe(200);
        var weather = await response.JsonAsync();
        weather.ShouldNotBeNull();
        weather.Value.ValueKind.ShouldBe(JsonValueKind.Array);
        weather.Value.EnumerateArray().ShouldNotBeEmpty();
        foreach (var day in weather.Value.EnumerateArray())
        {
            DateOnly.TryParse(day.GetProperty("date").GetString(), out _).ShouldBeTrue();
            day.GetProperty("temperatureC").TryGetInt32(out _).ShouldBeTrue();
            day.GetProperty("temperatureF").TryGetInt32(out _).ShouldBeTrue();
            day.GetProperty("summary").GetString().ShouldNotBeNullOrWhiteSpace();
        }
        var text = await context.WaitForResultAsync("#bff-api-result", value => value.StartsWith('['));
        using var displayed = JsonDocument.Parse(text);
        JsonElement.DeepEquals(displayed.RootElement, weather.Value).ShouldBeTrue();
        await AssertSessionPersistedAsync(context, sessionId);
    });

    [Fact]
    public Task InternalApi_WithoutLogin_ReturnsUnauthorized() => RunAsync(nameof(InternalApi_WithoutLogin_ReturnsUnauthorized), async context =>
    {
        (await context.Context.CookiesAsync()).ShouldBeEmpty();
        var response = await context.ClickForResponseAsync("#internal-api-button", "gateway/InternalDataProxy");
        response.Status.ShouldBe(401);
        response.Request.RedirectedFrom.ShouldBeNull();
        response.Request.RedirectedTo.ShouldBeNull();
        context.Page.Url.ShouldBe(context.FrontendUrl);
        var text = await context.WaitForResultAsync("#internal-api-result", value => value.Length > 0);
        text.ShouldBe("InternalDataProxy API call failed.");
    });

    [Fact]
    public Task InternalApi_WithLogin_ReturnsInternalData() => RunAsync(nameof(InternalApi_WithLogin_ReturnsInternalData), async context =>
    {
        var sessionId = await context.LoginAsync();
        var response = await context.ClickForResponseAsync("#internal-api-button", "gateway/InternalDataProxy");
        response.Status.ShouldBe(200);
        var data = await response.JsonAsync();
        data.ShouldNotBeNull();
        data.Value.ValueKind.ShouldBe(JsonValueKind.Array);
        data.Value.EnumerateArray().ShouldNotBeEmpty();
        foreach (var item in data.Value.EnumerateArray())
        {
            item.GetProperty("id").TryGetInt32(out _).ShouldBeTrue();
            item.GetProperty("name").GetString().ShouldNotBeNullOrWhiteSpace();
            item.GetProperty("createdAt").TryGetDateTime(out _).ShouldBeTrue();
            (item.GetProperty("isActive").ValueKind is JsonValueKind.True or JsonValueKind.False).ShouldBeTrue();
        }
        var text = await context.WaitForResultAsync("#internal-api-result", value => value.StartsWith('['));
        using var displayed = JsonDocument.Parse(text);
        JsonElement.DeepEquals(displayed.RootElement, data.Value).ShouldBeTrue();
        await AssertSessionPersistedAsync(context, sessionId);
    });

    [Fact]
    public Task Logout_AfterLogin_RemovesAccessToBothEndpoints() => RunAsync(nameof(Logout_AfterLogin_RemovesAccessToBothEndpoints), async context =>
    {
        var sessionId = await context.LoginAsync();
        var originalCookie = (await context.Context.CookiesAsync()).Single(cookie => cookie.Name == "session-id");
        (await context.Sessions.ReadTokenResponseAsync(sessionId)).ShouldNotBeNull();
        (await context.Sessions.ReadTicketAsync(sessionId)).ShouldNotBeNull();
        var beforeLogout = await context.ClickForResponseAsync("#userinfo-button", "gateway/TokenHandler/userinfo");
        beforeLogout.Status.ShouldBe(200);

        // Observe the new document response: the page has this URL before logout too.
        IResponse? logout = null;
        var returned = await context.Page.RunAndWaitForResponseAsync(async () =>
        {
            logout = await context.Page.RunAndWaitForResponseAsync(
                () => context.Page.Locator("#logout-button").ClickAsync(),
                response => new Uri(response.Url).AbsolutePath == "/gateway/TokenHandler/logout"
                    && response.Request.Method == "POST");
        }, response => response.Url == context.FrontendUrl && response.Request.Method == "GET"
            && response.Request.IsNavigationRequest);
        returned.Status.ShouldBe(200);
        logout.ShouldNotBeNull();
        logout.Status.ShouldBe(302);
        await context.Page.WaitForURLAsync(context.FrontendUrl);
        await context.Page.Locator("#login-button").WaitForAsync();

        context.Page.Url.ShouldBe(context.FrontendUrl);
        (await context.Context.CookiesAsync()).ShouldNotContain(cookie => cookie.Name == "session-id");
        var profile = await context.ClickForResponseAsync("#userinfo-button", "gateway/TokenHandler/userinfo");
        profile.Status.ShouldBe(401);
        var api = await context.ClickForResponseAsync("#bff-api-button", "gateway/weatherforecast");
        api.Status.ShouldBe(401);
        (await context.Sessions.ReadTokenResponseAsync(sessionId)).ShouldBeNull();
        (await context.Sessions.ReadTicketAsync(sessionId)).ShouldBeNull();
        (await context.Sessions.ReadSessionIdsAsync()).ShouldNotContain(sessionId);

        await context.Context.AddCookiesAsync([new Cookie
        {
            Name = originalCookie.Name,
            Value = originalCookie.Value,
            Domain = originalCookie.Domain,
            Path = originalCookie.Path,
            Expires = originalCookie.Expires,
            HttpOnly = originalCookie.HttpOnly,
            Secure = originalCookie.Secure,
            SameSite = originalCookie.SameSite
        }]);
        var replayedProfile = await context.ClickForResponseAsync("#userinfo-button", "gateway/TokenHandler/userinfo");
        replayedProfile.Status.ShouldBe(401);
        var replayedApi = await context.ClickForResponseAsync("#bff-api-button", "gateway/weatherforecast");
        replayedApi.Status.ShouldBe(401);
    });

    private static async Task AssertSessionPersistedAsync(BrowserScenario context, string sessionId)
    {
        (await context.Sessions.ReadSessionIdsAsync()).ShouldContain(sessionId);
        var ticket = await context.Sessions.ReadTicketAsync(sessionId);
        (ticket is { Length: > 0 }).ShouldBeTrue("The authenticated request must preserve the session ticket.");
        var tokens = await context.Sessions.ReadTokenResponseAsync(sessionId);
        tokens.ShouldNotBeNull();
        new[] { tokens.AccessToken, tokens.RefreshToken, tokens.IdToken }
            .All(value => !string.IsNullOrWhiteSpace(value))
            .ShouldBeTrue("The authenticated request must preserve the complete token response.");
    }

    private Task RunAsync(string name, Func<BrowserScenario, Task> test) => browser.RunAsync(name, output, async context =>
    {
        await WaitForFrontendControlsAsync(context.Page);
        await test(context);
    });

    private static async Task WaitForFrontendControlsAsync(IPage page)
    {
        foreach (var id in new[] { "login-button", "logout-button", "userinfo-button", "bff-api-button", "userinfo-result", "bff-api-result", "internal-api-button", "internal-api-result" })
        {
            var locator = page.Locator($"#{id}");
            await locator.WaitForAsync(new() { State = WaitForSelectorState.Attached });
            (await locator.CountAsync()).ShouldBe(1, $"Expected a unique #{id} on {page.Url}");
        }
    }
}
