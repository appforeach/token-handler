using AppForeach.TokenHandler.Options;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using AppForeach.TokenHandler.Endpoints;
using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Moq;

using static AppForeach.TokenHandler.Extensions.SessionExtensions;

namespace AppForeach.TokenHandler.Tests.Endpoints;

public class TokenHandlerEndpointsTests
{
    private const string IdpEndSession = "https://idp.test/logout?id_token_hint=abc";

    private readonly Mock<IAuthenticationService> _authenticationServiceMock = new();
    private readonly Mock<ITokenStorageService> _tokenStorageServiceMock = new();
    private readonly Mock<ISessionService> _sessionServiceMock = new();
    private readonly Mock<ITokenRevocationService> _tokenRevocationServiceMock = new();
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
    public async Task Authorize_WithoutReturnUrl_ChallengesOidcAndReturnsToRoot(string? returnUrl)
    {
        var result = Assert.IsType<ChallengeHttpResult>(await new LoginService().LoginAsync(_httpContext, returnUrl));

        Assert.Equal("oidc", Assert.Single(result.AuthenticationSchemes));
        Assert.False(result.Properties?.IsPersistent ?? false);
        Assert.Equal("/", result.Properties?.RedirectUri);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/custom/path")]
    [InlineData("/custom/path?x=1#y")]
    public async Task Authorize_WithLocalReturnUrl_ChallengesOidcAndReturnsToIt(string returnUrl)
    {
        var result = Assert.IsType<ChallengeHttpResult>(await new LoginService().LoginAsync(_httpContext, returnUrl));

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
    public async Task Authorize_WithNonLocalReturnUrl_ReturnsToRoot(string returnUrl)
    {
        var result = Assert.IsType<ChallengeHttpResult>(await new LoginService().LoginAsync(_httpContext, returnUrl));

        Assert.Equal("/", result.Properties?.RedirectUri);
    }

    [Fact]
    public async Task Logout_WithSession_RevokesTheRefreshTokenBeforeRemovingTheSession()
    {
        GivenSession("session-123");
        var calls = new List<string>();
        _tokenRevocationServiceMock
            .Setup(service => service.RevokeRefreshTokenAsync("refresh-token", It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("revoke"))
            .ReturnsAsync(true);
        _sessionServiceMock
            .Setup(service => service.RemoveAsync("session-123", It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("remove"))
            .Returns(Task.CompletedTask);

        await Logout();

        Assert.Equal(["revoke", "remove"], calls);
    }

    [Fact]
    public async Task Logout_WithSession_SignsOutOfBothSchemes_WithThePostLogoutUrlAndTheStoredIdToken()
    {
        UseOptions(new TokenHandlerOptions { PostLogoutRedirectUri = "https://localhost:3000/" });
        GivenSession("session-123");
        _authenticationServiceMock
            .Setup(service => service.SignOutAsync(_httpContext, "oidc", It.IsAny<AuthenticationProperties>()))
            .Callback(() => _httpContext.Response.Redirect(IdpEndSession))
            .Returns(Task.CompletedTask);

        var result = await Logout();

        Assert.IsType<EmptyHttpResult>(result);
        Assert.Equal(IdpEndSession, _httpContext.Response.Headers.Location.ToString());
        _authenticationServiceMock.Verify(
            service => service.SignOutAsync(_httpContext, "Cookies", null),
            Times.Once);
        _authenticationServiceMock.Verify(
            service => service.SignOutAsync(_httpContext, "oidc", It.Is<AuthenticationProperties>(p =>
                p.RedirectUri == "https://localhost:3000/"
                && p.GetParameter<string>(LogoutService.IdTokenHintParameter) == "id-token")),
            Times.Once);
    }

    [Fact]
    public async Task Logout_WhenTheOidcSignOutSetsNoRedirect_RedirectsToThePostLogoutUrl()
    {
        UseOptions(new TokenHandlerOptions { PostLogoutRedirectUri = "https://localhost:3000/" });
        GivenSession("session-123");

        var result = await Logout();

        Assert.Equal("https://localhost:3000/", Assert.IsType<RedirectHttpResult>(result).Url);
    }

    [Fact]
    public async Task Logout_WhenTheSessionHasNoRefreshToken_DoesNotRevoke()
    {
        GivenSession("session-123", refreshToken: null);

        await Logout();

        _tokenRevocationServiceMock.Verify(
            service => service.RevokeRefreshTokenAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _sessionServiceMock.Verify(service => service.RemoveAsync("session-123", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Logout_WhenRevocationFails_StillRemovesTheSessionAndSignsOut()
    {
        GivenSession("session-123");
        _tokenRevocationServiceMock
            .Setup(service => service.RevokeRefreshTokenAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        await Logout();

        AssertSessionEnded("session-123");
        _authenticationServiceMock.Verify(
            service => service.SignOutAsync(_httpContext, "oidc", It.IsAny<AuthenticationProperties>()),
            Times.Once);
    }

    [Fact]
    public async Task Logout_WhenRevocationTimesOut_StillRemovesTheSessionAndSignsOut()
    {
        GivenSession("session-123");
        _tokenRevocationServiceMock
            .Setup(service => service.RevokeRefreshTokenAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException("timed out"));

        await Logout();

        AssertSessionEnded("session-123");
        _authenticationServiceMock.Verify(
            service => service.SignOutAsync(_httpContext, "oidc", It.IsAny<AuthenticationProperties>()),
            Times.Once);
    }

    [Fact]
    public async Task Logout_WhenTheIdentityProviderSignOutFails_StillCompletesTheLocalLogout()
    {
        UseOptions(new TokenHandlerOptions { PostLogoutRedirectUri = "https://localhost:3000/" });
        GivenSession("session-123");
        _authenticationServiceMock
            .Setup(service => service.SignOutAsync(_httpContext, "oidc", It.IsAny<AuthenticationProperties>()))
            .ThrowsAsync(new InvalidOperationException("IDX20803: Unable to obtain configuration"));

        var result = await Logout();

        Assert.Equal("https://localhost:3000/", Assert.IsType<RedirectHttpResult>(result).Url);
        AssertSessionEnded("session-123");
    }

    [Fact]
    public async Task Logout_WithUnknownSession_DeletesTheCookieAndRedirectsWithoutCallingTheIdentityProvider()
    {
        UseOptions(new TokenHandlerOptions { PostLogoutRedirectUri = "https://localhost:3000/" });
        _httpContext.Request.Headers.Cookie = "session-id=unknown-session";

        var result = await Logout();

        Assert.Equal("https://localhost:3000/", Assert.IsType<RedirectHttpResult>(result).Url);
        Assert.Contains(_httpContext.Response.Headers.SetCookie, cookie => cookie!.StartsWith("session-id=;"));
        AssertIdentityProviderNotCalled();
    }

    [Fact]
    public async Task Logout_WithConfiguredCookieName_RemovesSessionAndDeletesConfiguredCookie()
    {
        UseOptions(new TokenHandlerOptions { CookieOptions = { Name = "custom-session" } });
        GivenSession("custom-session-id", cookieName: "custom-session");

        await Logout();

        _sessionServiceMock.Verify(service => service.RemoveAsync("custom-session-id", It.IsAny<CancellationToken>()), Times.Once);
        Assert.Contains(_httpContext.Response.Headers.SetCookie, cookie => cookie!.StartsWith("custom-session=;"));
    }

    [Fact]
    public async Task Logout_WithBearerAccessTokenAndNoCookie_DoesNotRemoveSession()
    {
        _httpContext.Request.Headers.Authorization = JwtBearerDefaults.AuthenticationScheme + " access-token";

        await Logout();

        _sessionServiceMock.Verify(
            storage => storage.RemoveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _tokenStorageServiceMock.Verify(
            storage => storage.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        Assert.Equal(0, _httpContext.Response.Headers.SetCookie.Count);
    }

    [Fact]
    public async Task Logout_WithBearerHeaderAndCookie_RemovesOnlyCookieSession()
    {
        _httpContext.Request.Headers.Authorization = JwtBearerDefaults.AuthenticationScheme + " access-token";
        GivenSession("cookie-session");

        await Logout();

        _sessionServiceMock.Verify(storage => storage.RemoveAsync("cookie-session", It.IsAny<CancellationToken>()), Times.Once);
        _sessionServiceMock.Verify(storage => storage.RemoveAsync("access-token", It.IsAny<CancellationToken>()), Times.Never);
        Assert.Contains(
            _httpContext.Response.Headers.SetCookie,
            cookie => cookie!.StartsWith("session-id=;"));
    }

    [Fact]
    public async Task Logout_WithoutSession_RedirectsToThePostLogoutUrlWithoutCallingTheIdentityProvider()
    {
        UseOptions(new TokenHandlerOptions { PostLogoutRedirectUri = "https://localhost:3000/" });

        var result = await Logout();

        Assert.Equal("https://localhost:3000/", Assert.IsType<RedirectHttpResult>(result).Url);
        _sessionServiceMock.Verify(
            storage => storage.RemoveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        Assert.Equal(0, _httpContext.Response.Headers.SetCookie.Count);
        AssertIdentityProviderNotCalled();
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

    private void UseOptions(TokenHandlerOptions options)
    {
        _httpContext.RequestServices = new ServiceCollection()
            .AddSingleton(_authenticationServiceMock.Object)
            .AddSingleton(Microsoft.Extensions.Options.Options.Create(options))
            .BuildServiceProvider();
    }

    private void GivenSession(string sessionId, string? refreshToken = "refresh-token", string cookieName = "session-id")
    {
        _httpContext.Request.Headers.Cookie = $"{cookieName}={sessionId}";
        _tokenStorageServiceMock
            .Setup(storage => storage.GetAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OpenIdConnectMessage
            {
                AccessToken = "access-token",
                RefreshToken = refreshToken,
                IdToken = "id-token"
            });
    }

    private void AssertSessionEnded(string sessionId)
    {
        _sessionServiceMock.Verify(storage => storage.RemoveAsync(sessionId, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Contains(_httpContext.Response.Headers.SetCookie, cookie => cookie!.StartsWith("session-id=;"));
    }

    private void AssertIdentityProviderNotCalled()
    {
        _tokenRevocationServiceMock.Verify(
            service => service.RevokeRefreshTokenAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _authenticationServiceMock.Verify(
            service => service.SignOutAsync(_httpContext, "oidc", It.IsAny<AuthenticationProperties>()),
            Times.Never);
    }

    private Task<IResult> Logout() =>
        LogoutWithConfiguredAuthentication();

    private Task<IResult> LogoutWithConfiguredAuthentication()
    {
        var cookieName = _httpContext.RequestServices.GetRequiredService<IOptions<TokenHandlerOptions>>().Value.CookieOptions.Name;
        var sessionId = _httpContext.Request.Cookies[cookieName];
        var authentication = string.IsNullOrWhiteSpace(sessionId)
            ? AuthenticateResult.NoResult()
            : AuthenticateResult.Success(new AuthenticationTicket(
                new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                    [new System.Security.Claims.Claim(SessionIdClaimType, sessionId)], "Cookies")),
                "Cookies"));
        _authenticationServiceMock.Setup(service => service.AuthenticateAsync(_httpContext, "Cookies"))
            .ReturnsAsync(authentication);

        return new LogoutService(
            _tokenStorageServiceMock.Object,
            _sessionServiceMock.Object,
            _tokenRevocationServiceMock.Object,
            NullLogger<LogoutService>.Instance,
            _httpContext.RequestServices.GetRequiredService<IOptions<TokenHandlerOptions>>()).LogoutAsync(_httpContext);
    }
}
