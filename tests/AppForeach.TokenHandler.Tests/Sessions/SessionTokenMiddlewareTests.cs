using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Tokens;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Authentication;
using System.Security.Claims;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Moq;

using static AppForeach.TokenHandler.Sessions.Extensions.SessionExtensions;

namespace AppForeach.TokenHandler.Tests.Sessions;

public class SessionTokenMiddlewareTests
{
    private readonly Mock<RequestDelegate> _nextMock = new();
    private readonly Mock<ITokenService> _tokenServiceMock = new();
    private readonly SessionTokenMiddleware _middleware;

    public SessionTokenMiddlewareTests()
    {
        _middleware = new SessionTokenMiddleware(
            _nextMock.Object,
            _tokenServiceMock.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<SessionTokenMiddleware>.Instance);
    }

    [Fact]
    public async Task InvokeAsync_WithAuthenticatedTicketWithoutSessionId_Returns401()
    {
        var context = new DefaultHttpContext();
        var authentication = new Mock<IAuthenticationService>();
        authentication.Setup(service => service.AuthenticateAsync(context, "Cookies"))
            .ReturnsAsync(AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "user")], "Cookies")), "Cookies")));
        context.RequestServices = new ServiceCollection().AddSingleton(authentication.Object).BuildServiceProvider();

        await _middleware.InvokeAsync(context);

        context.Response.StatusCode.ShouldBe(StatusCodes.Status401Unauthorized);
        _tokenServiceMock.Verify(service => service.GetAccessToken(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _nextMock.Verify(next => next(context), Times.Never);
    }

    [Fact]
    public void Constructor_WithValidParameters_InitializesMiddleware()
    {
        var middleware = new SessionTokenMiddleware(
            Mock.Of<RequestDelegate>(),
            Mock.Of<ITokenService>(), Microsoft.Extensions.Logging.Abstractions.NullLogger<SessionTokenMiddleware>.Instance);

        middleware.ShouldNotBeNull();
    }

    [Fact]
    public async Task InvokeAsync_WithoutSession_Returns401AndDoesNotCallNext()
    {
        var context = CreateContext();

        await _middleware.InvokeAsync(context);

        context.Response.StatusCode.ShouldBe(StatusCodes.Status401Unauthorized);
        _tokenServiceMock.Verify(service => service.GetAccessToken(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _nextMock.Verify(next => next(context), Times.Never);
    }

    [Fact]
    public async Task InvokeAsync_WithBearerHeaderAndNoCookie_Returns401()
    {
        var context = CreateContext();
        context.Request.Headers.Authorization = JwtBearerDefaults.AuthenticationScheme + " access-token-value";

        await _middleware.InvokeAsync(context);

        context.Response.StatusCode.ShouldBe(StatusCodes.Status401Unauthorized);
        _tokenServiceMock.Verify(service => service.GetAccessToken(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _nextMock.Verify(next => next(context), Times.Never);
    }

    [Fact]
    public async Task InvokeAsync_WithCookieSession_SetsAuthorizationFromStoredToken()
    {
        const string sessionId = "session-token-123";
        var context = CreateContext(sessionId);
        SetupToken(sessionId, new OpenIdConnectMessage { AccessToken = "valid-access-token" });

        await _middleware.InvokeAsync(context);

        context.Request.Headers.Authorization.ToString().ShouldBe(JwtBearerDefaults.AuthenticationScheme + " valid-access-token");
        context.Items.ShouldBeEmpty();
        _nextMock.Verify(next => next(context), Times.Once);
    }

    [Fact]
    public async Task InvokeAsync_WithCookieForUnknownSession_Returns401()
    {
        var context = CreateContext("unknown");
        SetupToken("unknown", null);

        await _middleware.InvokeAsync(context);

        context.Response.StatusCode.ShouldBe(StatusCodes.Status401Unauthorized);
        _nextMock.Verify(next => next(context), Times.Never);
    }

    [Fact]
    public async Task InvokeAsync_WhenRefreshFails_LeavesIncomingAuthorizationHeaderUnchanged()
    {
        const string sessionId = "cookie-session-123";
        var context = CreateContext(sessionId);
        context.Request.Headers.Authorization = $"{JwtBearerDefaults.AuthenticationScheme} caller-token";
        _tokenServiceMock.Setup(service => service.GetAccessToken(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        await _middleware.InvokeAsync(context);

        context.Request.Headers.Authorization.ToString().ShouldBe($"{JwtBearerDefaults.AuthenticationScheme} caller-token");
    }

    [Fact]
    public async Task InvokeAsync_WithBareBearerSchemeAndNoCookie_Returns401()
    {
        var context = CreateContext();
        context.Request.Headers.Authorization = JwtBearerDefaults.AuthenticationScheme;

        await _middleware.InvokeAsync(context);

        context.Response.StatusCode.ShouldBe(StatusCodes.Status401Unauthorized);
        _tokenServiceMock.Verify(service => service.GetAccessToken(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _nextMock.Verify(next => next(context), Times.Never);
    }

    [Fact]
    public async Task InvokeAsync_WithCookieAuthentication_ExtractsTokenFromCookie()
    {
        const string sessionId = "cookie-session-token";
        var context = CreateContext(sessionId);
        SetupToken(sessionId, new OpenIdConnectMessage { AccessToken = "valid-access-token" });

        await _middleware.InvokeAsync(context);

        context.Request.Headers.Authorization.ToString().ShouldBe(JwtBearerDefaults.AuthenticationScheme + " valid-access-token");
        context.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task InvokeAsync_UsesSessionIdFromAuthenticatedTicket()
    {
        const string sessionId = "custom-cookie-session";
        var context = CreateContext(sessionId);
        var middleware = new SessionTokenMiddleware(_nextMock.Object, _tokenServiceMock.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<SessionTokenMiddleware>.Instance);
        SetupToken(sessionId, new OpenIdConnectMessage { AccessToken = "custom-access-token" });

        await middleware.InvokeAsync(context);

        context.Request.Headers.Authorization.ToString().ShouldBe(JwtBearerDefaults.AuthenticationScheme + " custom-access-token");
        _tokenServiceMock.Verify(service => service.GetAccessToken(sessionId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task InvokeAsync_WithCookieAndBearerHeader_UsesCookieSession()
    {
        const string sessionId = "cookie-session-token";
        var context = CreateContext(sessionId);
        context.Request.Headers.Authorization = $"{JwtBearerDefaults.AuthenticationScheme} caller-access-token";
        SetupToken(sessionId, new OpenIdConnectMessage { AccessToken = "valid-access-token" });

        await _middleware.InvokeAsync(context);

        context.Request.Headers.Authorization.ToString().ShouldBe(JwtBearerDefaults.AuthenticationScheme + " valid-access-token");
        _tokenServiceMock.Verify(service => service.GetAccessToken(sessionId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task InvokeAsync_WithExpiringToken_UsesCurrentlyStoredToken()
    {
        const string sessionId = "expiring-cookie-session";
        var context = CreateContext(sessionId);
        var token = new OpenIdConnectMessage { AccessToken = "expiring-access-token", RefreshToken = "refresh-token" };
        SetupToken(sessionId, token);

        await _middleware.InvokeAsync(context);

        context.Request.Headers.Authorization.ToString().ShouldBe(JwtBearerDefaults.AuthenticationScheme + " expiring-access-token");
    }

    [Fact]
    public async Task InvokeAsync_WithBearerAccessTokenAndNoCookie_Returns401()
    {
        var context = CreateContext();
        context.Request.Headers.Authorization = $"{JwtBearerDefaults.AuthenticationScheme} access-token-value   ";

        await _middleware.InvokeAsync(context);

        context.Response.StatusCode.ShouldBe(StatusCodes.Status401Unauthorized);
        _tokenServiceMock.Verify(service => service.GetAccessToken(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _nextMock.Verify(next => next(context), Times.Never);
    }

    private void SetupToken(string sessionId, OpenIdConnectMessage? token) =>
        _tokenServiceMock.Setup(service => service.GetAccessToken(sessionId, It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult(token?.AccessToken));

    [Fact]
    public async Task DenialLogsUserDetailsWithoutTraceOrReason()
    {
        var logger = new LoggingTests.Recorder<SessionTokenMiddleware>();
        var context = CreateContext("private-session");
        _tokenServiceMock.Setup(service => service.GetAccessToken("private-session", It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);
        var middleware = new SessionTokenMiddleware(_nextMock.Object, _tokenServiceMock.Object, logger);

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.ShouldBe(StatusCodes.Status401Unauthorized);
        var record = logger.Records.ShouldHaveSingleItem();
        record.ShouldNotContain("Reason", Case.Sensitive);
        record.ShouldNotContain("TraceId", Case.Sensitive);
        record.ShouldNotContain("private-session", Case.Sensitive);
    }

    [Theory]
    [InlineData("sub", "given_name", "family_name")]
    [InlineData(ClaimTypes.NameIdentifier, ClaimTypes.GivenName, ClaimTypes.Surname)]
    public async Task MissingSessionLogsUserDetails(string subject, string givenName, string surname)
    {
        var context = CreateContext();
        context.User = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(subject, "user-42"), new Claim(givenName, "Ada"), new Claim(surname, "Lovelace")
        ], "Cookies"));
        var logger = new LoggingTests.Recorder<SessionTokenMiddleware>();
        var middleware = new SessionTokenMiddleware(_nextMock.Object, _tokenServiceMock.Object, logger);

        await middleware.InvokeAsync(context);

        var record = logger.Records.ShouldHaveSingleItem();
        record.ShouldContain("Ada Lovelace", Case.Sensitive);
        record.ShouldContain("user-42", Case.Sensitive);
        record.ShouldNotContain("Reason", Case.Sensitive);
    }

    private static DefaultHttpContext CreateContext(string? sessionId = null)
    {
        var context = new DefaultHttpContext();
        var authentication = new Mock<IAuthenticationService>();
        var result = sessionId is null
            ? AuthenticateResult.NoResult()
            : AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity([new Claim(SessionIdClaimType, sessionId)], "Cookies")),
                "Cookies"));
        authentication.Setup(service => service.AuthenticateAsync(context, "Cookies")).ReturnsAsync(result);
        context.RequestServices = new ServiceCollection().AddSingleton(authentication.Object).BuildServiceProvider();
        return context;
    }
}
