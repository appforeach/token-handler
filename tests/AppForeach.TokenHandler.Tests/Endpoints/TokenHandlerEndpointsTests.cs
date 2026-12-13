using AppForeach.TokenHandler.Options;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using AppForeach.TokenHandler.Endpoints;
using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Middleware;
using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace AppForeach.TokenHandler.Tests.Endpoints;

public class TokenHandlerEndpointsTests
{
    private const string IdpEndSession = "https://idp.test/logout?id_token_hint=abc";

    private readonly Mock<IAuthenticationService> _authenticationServiceMock = new();
    private readonly Mock<ITokenStorageService> _tokenStorageServiceMock = new();
    private readonly DefaultHttpContext _httpContext;

    public TokenHandlerEndpointsTests()
    {
        _httpContext = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection()
                .AddSingleton(_authenticationServiceMock.Object)
                .AddSingleton(Microsoft.Extensions.Options.Options.Create(new TokenHandlerOptions()))
                .BuildServiceProvider()
        };
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Authorize_WithoutReturnUrl_ChallengesOidcAndReturnsToRoot(string? returnUrl)
    {
        var result = TokenHandlerEndpoints.Authorize(returnUrl);

        Assert.Equal("oidc", Assert.Single(result.AuthenticationSchemes));
        Assert.Equal("/", result.Properties?.RedirectUri);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/custom/path")]
    [InlineData("/custom/path?x=1#y")]
    public void Authorize_WithLocalReturnUrl_ChallengesOidcAndReturnsToIt(string returnUrl)
    {
        var result = TokenHandlerEndpoints.Authorize(returnUrl);

        Assert.Equal("oidc", Assert.Single(result.AuthenticationSchemes));
        Assert.Equal(returnUrl, result.Properties?.RedirectUri);
    }

    [Theory]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example/")]
    [InlineData("/\\evil.example/")]
    [InlineData("javascript:alert(1)")]
    [InlineData("custom/path")]
    [InlineData("/path\r\nLocation: https://evil.example/")]
    public void Authorize_WithNonLocalReturnUrl_ReturnsToRoot(string returnUrl)
    {
        var result = TokenHandlerEndpoints.Authorize(returnUrl);

        Assert.Equal("/", result.Properties?.RedirectUri);
    }

    [Fact]
    public async Task Logout_SignsOutOfBothSchemes_AndKeepsTheIdentityProviderRedirect()
    {
        _authenticationServiceMock
            .Setup(service => service.SignOutAsync(_httpContext, "oidc", It.IsAny<AuthenticationProperties>()))
            .Callback(() => _httpContext.Response.Redirect(IdpEndSession))
            .Returns(Task.CompletedTask);

        var result = await Logout();

        Assert.IsType<EmptyHttpResult>(result.Result);
        Assert.Equal(IdpEndSession, _httpContext.Response.Headers.Location.ToString());
        _authenticationServiceMock.Verify(
            service => service.SignOutAsync(_httpContext, "Cookies", null),
            Times.Once);
        _authenticationServiceMock.Verify(
            service => service.SignOutAsync(_httpContext, "oidc", It.Is<AuthenticationProperties>(p => p.RedirectUri == "/")),
            Times.Once);
    }

    [Fact]
    public async Task Logout_WhenTheOidcSignOutSetsNoRedirect_RedirectsToRoot()
    {
        var result = await Logout();

        Assert.Equal("/", Assert.IsType<RedirectHttpResult>(result.Result).Url);
    }

    [Fact]
    public async Task Logout_WhenTheIdentityProviderSignOutFails_StillCompletesTheLocalLogout()
    {
        _httpContext.Request.Headers.Cookie = "session-id=session-123";
        _authenticationServiceMock
            .Setup(service => service.SignOutAsync(_httpContext, "oidc", It.IsAny<AuthenticationProperties>()))
            .ThrowsAsync(new InvalidOperationException("IDX20803: Unable to obtain configuration"));

        var result = await Logout();

        Assert.Equal("/", Assert.IsType<RedirectHttpResult>(result.Result).Url);
        _tokenStorageServiceMock.Verify(storage => storage.RemoveAsync("session-123", It.IsAny<CancellationToken>()), Times.Once);
        Assert.Contains(
            _httpContext.Response.Headers.SetCookie,
            cookie => cookie!.StartsWith("session-id=;"));
    }

    [Fact]
    public async Task Logout_WithSessionCookie_RemovesSessionAndDeletesCookie()
    {
        _httpContext.Request.Headers.Cookie = "session-id=session-123";

        await Logout();

        _tokenStorageServiceMock.Verify(storage => storage.RemoveAsync("session-123", It.IsAny<CancellationToken>()), Times.Once);
        Assert.Contains(
            _httpContext.Response.Headers.SetCookie,
            cookie => cookie!.StartsWith("session-id=;"));
    }

    [Fact]
    public async Task Logout_WithConfiguredCookieName_RemovesSessionAndDeletesConfiguredCookie()
    {
        var services = new ServiceCollection()
            .AddSingleton(_authenticationServiceMock.Object)
            .AddSingleton(Microsoft.Extensions.Options.Options.Create(new TokenHandlerOptions { AuthenticationCookieName = "custom-session" }))
            .BuildServiceProvider();
        _httpContext.RequestServices = services;
        _httpContext.Request.Headers.Cookie = "custom-session=custom-session-id";

        await Logout();

        _tokenStorageServiceMock.Verify(storage => storage.RemoveAsync("custom-session-id", It.IsAny<CancellationToken>()), Times.Once);
        Assert.Contains(_httpContext.Response.Headers.SetCookie, cookie => cookie!.StartsWith("custom-session=;"));
    }

    [Fact]
    public async Task Logout_WithSessionTheMiddlewareResolvedFromTheHeader_RemovesIt()
    {
        // The middleware has replaced "Authorization: Bearer header-session" with the access token by now.
        _httpContext.Items[TokenHandlerSessionId.ItemKey] = "header-session";
        _httpContext.Request.Headers.Authorization = JwtBearerDefaults.AuthenticationScheme + " access-token";

        await Logout();

        _tokenStorageServiceMock.Verify(storage => storage.RemoveAsync("header-session", It.IsAny<CancellationToken>()), Times.Once);
        _tokenStorageServiceMock.Verify(storage => storage.RemoveAsync("access-token", It.IsAny<CancellationToken>()), Times.Never);
        Assert.Equal(0, _httpContext.Response.Headers.SetCookie.Count);
    }

    [Fact]
    public async Task Logout_WithBearerSessionAndNoMiddleware_RemovesIt()
    {
        _httpContext.Request.Headers.Authorization = JwtBearerDefaults.AuthenticationScheme + " header-session";

        await Logout();

        _tokenStorageServiceMock.Verify(storage => storage.RemoveAsync("header-session", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Logout_WithDifferentHeaderAndCookieSessions_RemovesBoth()
    {
        _httpContext.Items[TokenHandlerSessionId.ItemKey] = "header-session";
        _httpContext.Request.Headers.Cookie = "session-id=cookie-session";

        await Logout();

        _tokenStorageServiceMock.Verify(storage => storage.RemoveAsync("header-session", It.IsAny<CancellationToken>()), Times.Once);
        _tokenStorageServiceMock.Verify(storage => storage.RemoveAsync("cookie-session", It.IsAny<CancellationToken>()), Times.Once);
        Assert.Contains(
            _httpContext.Response.Headers.SetCookie,
            cookie => cookie!.StartsWith("session-id=;"));
    }

    [Fact]
    public async Task Logout_WithoutSession_LeavesStorageAndCookiesAlone()
    {
        await Logout();

        _tokenStorageServiceMock.Verify(
            storage => storage.RemoveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        Assert.Equal(0, _httpContext.Response.Headers.SetCookie.Count);
    }

    [Fact]
    public void UserInfo_ReturnsPlaceholderAsPlainText()
    {
        var result = TokenHandlerEndpoints.UserInfo();

        // TypedResults.Text fills in text/plain when it executes; TokenHandlerPipelineTests checks the response.
        Assert.Equal("TBD", result.ResponseContent);
    }

    [Theory]
    [InlineData("/TokenHandler", "TokenHandler.Logout")]
    [InlineData("/tokenhandler/", "TokenHandler.Logout")]
    [InlineData("/bff", "TokenHandler[/bff].Logout")]
    [InlineData("", "TokenHandler[/].Logout")]
    public void EndpointName_IncludesTheRoutePrefixUnlessItIsTheDefault(string routePrefix, string expected)
    {
        Assert.Equal(expected, TokenHandlerEndpoints.EndpointName(routePrefix, "Logout"));
    }

    private Task<Results<EmptyHttpResult, RedirectHttpResult>> Logout() =>
        TokenHandlerEndpoints.Logout(
            _httpContext,
            _tokenStorageServiceMock.Object,
            NullLoggerFactory.Instance,
            _httpContext.RequestServices.GetRequiredService<IOptions<TokenHandlerOptions>>());
}
