using AppForeach.TokenHandler.Options;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Middleware;
using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Moq;

namespace AppForeach.TokenHandler.Tests.Middleware;

public class SessionTokenMiddlewareTests
{
    private readonly Mock<RequestDelegate> _nextMock = new();
    private readonly Mock<ITokenService> _tokenServiceMock = new();
    private readonly SessionTokenMiddleware _middleware;

    public SessionTokenMiddlewareTests()
    {
        _middleware = new SessionTokenMiddleware(
            _nextMock.Object,
            _tokenServiceMock.Object,
            Microsoft.Extensions.Options.Options.Create(new TokenHandlerOptions()));
    }

    [Fact]
    public void Constructor_WithValidParameters_InitializesMiddleware()
    {
        var middleware = new SessionTokenMiddleware(
            Mock.Of<RequestDelegate>(),
            Mock.Of<ITokenService>(),
            Microsoft.Extensions.Options.Options.Create(new TokenHandlerOptions()));

        Assert.NotNull(middleware);
    }

    [Fact]
    public async Task InvokeAsync_WithoutSession_Returns401AndDoesNotCallNext()
    {
        var context = new DefaultHttpContext();

        await _middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        _tokenServiceMock.Verify(service => service.GetAccessToken(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _nextMock.Verify(next => next(context), Times.Never);
    }

    [Fact]
    public async Task InvokeAsync_WithBearerHeaderAndNoCookie_Returns401()
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = JwtBearerDefaults.AuthenticationScheme + " access-token-value";

        await _middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        _tokenServiceMock.Verify(service => service.GetAccessToken(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _nextMock.Verify(next => next(context), Times.Never);
    }

    [Fact]
    public async Task InvokeAsync_WithCookieSession_SetsAuthorizationFromStoredToken()
    {
        const string sessionId = "session-token-123";
        var context = new DefaultHttpContext();
        context.Request.Cookies = new MockRequestCookieCollection(new Dictionary<string, string> { ["session-id"] = sessionId });
        SetupToken(sessionId, new OpenIdConnectMessage { AccessToken = "valid-access-token" });

        await _middleware.InvokeAsync(context);

        Assert.Equal(JwtBearerDefaults.AuthenticationScheme + " valid-access-token", context.Request.Headers.Authorization.ToString());
        Assert.False(context.Items.Any());
        _nextMock.Verify(next => next(context), Times.Once);
    }

    [Fact]
    public async Task InvokeAsync_WithCookieForUnknownSession_Returns401()
    {
        var context = new DefaultHttpContext();
        context.Request.Cookies = new MockRequestCookieCollection(new Dictionary<string, string> { ["session-id"] = "unknown" });
        SetupToken("unknown", null);

        await _middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        _nextMock.Verify(next => next(context), Times.Never);
    }

    [Fact]
    public async Task InvokeAsync_WhenRefreshFails_LeavesIncomingAuthorizationHeaderUnchanged()
    {
        const string sessionId = "cookie-session-123";
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = $"{JwtBearerDefaults.AuthenticationScheme} caller-token";
        context.Request.Cookies = new MockRequestCookieCollection(new Dictionary<string, string> { ["session-id"] = sessionId });
        _tokenServiceMock.Setup(service => service.GetAccessToken(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        await _middleware.InvokeAsync(context);

        Assert.Equal($"{JwtBearerDefaults.AuthenticationScheme} caller-token", context.Request.Headers.Authorization.ToString());
    }

    [Fact]
    public async Task InvokeAsync_WithBareBearerSchemeAndNoCookie_Returns401()
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = JwtBearerDefaults.AuthenticationScheme;

        await _middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        _tokenServiceMock.Verify(service => service.GetAccessToken(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _nextMock.Verify(next => next(context), Times.Never);
    }

    [Fact]
    public async Task InvokeAsync_WithCookieAuthentication_ExtractsTokenFromCookie()
    {
        const string sessionId = "cookie-session-token";
        var context = new DefaultHttpContext();
        context.Request.Cookies = new MockRequestCookieCollection(new Dictionary<string, string>
        {
            ["session-id"] = sessionId
        });
        SetupToken(sessionId, new OpenIdConnectMessage { AccessToken = "valid-access-token" });

        await _middleware.InvokeAsync(context);

        Assert.Equal(JwtBearerDefaults.AuthenticationScheme + " valid-access-token", context.Request.Headers.Authorization.ToString());
        Assert.False(context.Items.Any());
    }

    [Fact]
    public async Task InvokeAsync_WithConfiguredCookieName_ExtractsTokenFromCookie()
    {
        const string sessionId = "custom-cookie-session";
        var middleware = new SessionTokenMiddleware(
            _nextMock.Object,
            _tokenServiceMock.Object,
            Microsoft.Extensions.Options.Options.Create(new TokenHandlerOptions { AuthenticationCookieName = "custom-session" }));
        var context = new DefaultHttpContext();
        context.Request.Cookies = new MockRequestCookieCollection(new Dictionary<string, string>
        {
            ["custom-session"] = sessionId
        });
        SetupToken(sessionId, new OpenIdConnectMessage { AccessToken = "custom-access-token" });

        await middleware.InvokeAsync(context);

        Assert.Equal(JwtBearerDefaults.AuthenticationScheme + " custom-access-token", context.Request.Headers.Authorization.ToString());
        _tokenServiceMock.Verify(service => service.GetAccessToken(sessionId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task InvokeAsync_WithCookieAndBearerHeader_UsesCookieSession()
    {
        const string sessionId = "cookie-session-token";
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = $"{JwtBearerDefaults.AuthenticationScheme} caller-access-token";
        context.Request.Cookies = new MockRequestCookieCollection(new Dictionary<string, string>
        {
            ["session-id"] = sessionId
        });
        SetupToken(sessionId, new OpenIdConnectMessage { AccessToken = "valid-access-token" });

        await _middleware.InvokeAsync(context);

        Assert.Equal(JwtBearerDefaults.AuthenticationScheme + " valid-access-token", context.Request.Headers.Authorization.ToString());
        _tokenServiceMock.Verify(service => service.GetAccessToken(sessionId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task InvokeAsync_WithExpiringToken_UsesCurrentlyStoredToken()
    {
        const string sessionId = "expiring-cookie-session";
        var context = new DefaultHttpContext();
        context.Request.Cookies = new MockRequestCookieCollection(new Dictionary<string, string> { ["session-id"] = sessionId });
        var token = new OpenIdConnectMessage { AccessToken = "expiring-access-token", RefreshToken = "refresh-token" };
        SetupToken(sessionId, token);

        await _middleware.InvokeAsync(context);

        Assert.Equal(JwtBearerDefaults.AuthenticationScheme + " expiring-access-token", context.Request.Headers.Authorization.ToString());
    }

    [Fact]
    public async Task InvokeAsync_WithBearerAccessTokenAndNoCookie_Returns401()
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = $"{JwtBearerDefaults.AuthenticationScheme} access-token-value   ";

        await _middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        _tokenServiceMock.Verify(service => service.GetAccessToken(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _nextMock.Verify(next => next(context), Times.Never);
    }

    private void SetupToken(string sessionId, OpenIdConnectMessage? token) =>
        _tokenServiceMock.Setup(service => service.GetAccessToken(sessionId, It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult(token?.AccessToken));

    private sealed class MockRequestCookieCollection(Dictionary<string, string> cookies) : IRequestCookieCollection
    {
        public string? this[string key] => cookies.TryGetValue(key, out var value) ? value : null;
        public int Count => cookies.Count;
        public ICollection<string> Keys => cookies.Keys;
        public bool ContainsKey(string key) => cookies.ContainsKey(key);
        public bool TryGetValue(string key, out string value) => cookies.TryGetValue(key, out value!);
        public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => cookies.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
