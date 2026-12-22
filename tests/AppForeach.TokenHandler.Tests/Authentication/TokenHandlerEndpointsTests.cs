using AppForeach.TokenHandler.Authentication;
using AppForeach.TokenHandler.Configuration.Options;
using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Tests.Common;
using AppForeach.TokenHandler.Tokens;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Moq;

using static AppForeach.TokenHandler.Sessions.Extensions.SessionExtensions;

namespace AppForeach.TokenHandler.Tests.Authentication;

public class TokenHandlerEndpointsTests
{
    private const string IdpEndSession = "https://idp.test/logout?id_token_hint=abc";

    private readonly Mock<IAuthenticationService> _authenticationServiceMock = new();
    private readonly Mock<ITokenStorageService> _tokenStorageServiceMock = new();
    private readonly Mock<ISessionService> _sessionServiceMock = new();
    private readonly Mock<ITokenService> _tokenServiceMock = new();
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
        _httpContext.Request.QueryString = returnUrl is null ? QueryString.Empty : QueryString.Create("returnUrl", returnUrl);
        var result = Assert.IsType<ChallengeHttpResult>(await new LoginService(_httpContext.RequestServices.GetRequiredService<IOptions<TokenHandlerOptions>>()).LoginAsync(_httpContext));

        Assert.Empty(result.AuthenticationSchemes);
        Assert.False(result.Properties?.IsPersistent ?? false);
        Assert.Equal("/", result.Properties?.RedirectUri);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/custom/path")]
    [InlineData("/custom/path?x=1#y")]
    public async Task Authorize_WithLocalReturnUrl_ChallengesOidcAndReturnsToIt(string returnUrl)
    {
        _httpContext.Request.QueryString = QueryString.Create("returnUrl", returnUrl);
        var result = Assert.IsType<ChallengeHttpResult>(await new LoginService(_httpContext.RequestServices.GetRequiredService<IOptions<TokenHandlerOptions>>()).LoginAsync(_httpContext));

        Assert.Empty(result.AuthenticationSchemes);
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
        _httpContext.Request.QueryString = QueryString.Create("returnUrl", returnUrl);
        var result = Assert.IsType<ChallengeHttpResult>(await new LoginService(_httpContext.RequestServices.GetRequiredService<IOptions<TokenHandlerOptions>>()).LoginAsync(_httpContext));

        Assert.Equal("/", result.Properties?.RedirectUri);
    }

    [Theory]
    [InlineData("/dashboard", true)]
    [InlineData("https://frontend.example/app", true)]
    [InlineData("https://FRONTEND.example:443/app/orders?sort=date#latest", true)]
    [InlineData("http://other.example:3000/home", true)]
    [InlineData("https://frontend.example/application", false)]
    [InlineData("https://frontend.example/App", false)]
    [InlineData("http://frontend.example/app", false)]
    [InlineData("https://frontend.example:8443/app", false)]
    [InlineData("https://frontend.example.evil.test/app", false)]
    [InlineData("https://frontend.example@evil.test/app", false)]
    [InlineData("https://user@frontend.example/app", false)]
    [InlineData("https://frontend.example/app/../other", false)]
    [InlineData("https://frontend.example/app/%2e%2e/other", false)]
    [InlineData("https://frontend.example/app/%2fother", false)]
    [InlineData("https://frontend.example/app/%5cother", false)]
    [InlineData("https://frontend.example/app/%0d", false)]
    [InlineData("https://frontend.example/app/%zz", false)]
    [InlineData("https:///app", false)]
    [InlineData("https://front end.example/app", false)]
    [InlineData("/%2fevil.example", false)]
    [InlineData("/path/../evil", false)]
    [InlineData(" https://frontend.example/app", false)]
    public async Task Authorize_WithConfiguredPrefixes_SelectsOnlyAllowedDestinations(string returnUrl, bool allowed)
    {
        UseOptions(new TokenHandlerOptions
        {
            AllowedRedirectUrls = ["https://frontend.example/app/", "http://other.example:3000"]
        });
        _httpContext.Request.QueryString = QueryString.Create("returnUrl", returnUrl);
        var result = Assert.IsType<ChallengeHttpResult>(await new LoginService(
            _httpContext.RequestServices.GetRequiredService<IOptions<TokenHandlerOptions>>()).LoginAsync(_httpContext));

        Assert.Equal(allowed ? returnUrl : "/", result.Properties?.RedirectUri);
    }

    [Theory]
    [InlineData("/local", "/local")]
    [InlineData("https://frontend.example/app", "/")]
    public async Task Authorize_WithNullPrefixes_RetainsLocalOnlyPolicy(string returnUrl, string expected)
    {
        UseOptions(new TokenHandlerOptions { AllowedRedirectUrls = null! });
        _httpContext.Request.QueryString = QueryString.Create("returnUrl", returnUrl);
        var result = Assert.IsType<ChallengeHttpResult>(await new LoginService(
            _httpContext.RequestServices.GetRequiredService<IOptions<TokenHandlerOptions>>()).LoginAsync(_httpContext));

        Assert.Equal(expected, result.Properties?.RedirectUri);
    }

    [Fact]
    public async Task Authorize_WithInvalidPrefix_IgnoresItAndChecksRemainingPrefixes()
    {
        UseOptions(new TokenHandlerOptions { AllowedRedirectUrls = ["https://evil.example/*", "https://frontend.example/app"] });
        _httpContext.Request.QueryString = QueryString.Create("returnUrl", "https://frontend.example/app/orders");
        var service = new LoginService(_httpContext.RequestServices.GetRequiredService<IOptions<TokenHandlerOptions>>());

        var allowed = Assert.IsType<ChallengeHttpResult>(await service.LoginAsync(_httpContext));
        Assert.Equal("https://frontend.example/app/orders", allowed.Properties?.RedirectUri);

        _httpContext.Request.QueryString = QueryString.Create("returnUrl", "https://evil.example/orders");
        var rejected = Assert.IsType<ChallengeHttpResult>(await service.LoginAsync(_httpContext));
        Assert.Equal("/", rejected.Properties?.RedirectUri);
    }

    [Fact]
    public async Task Authorize_WithRepeatedReturnUrl_ReturnsToRoot()
    {
        _httpContext.Request.QueryString = new QueryString("?returnUrl=/first&ReturnUrl=/second");
        var result = Assert.IsType<ChallengeHttpResult>(await new LoginService(
            _httpContext.RequestServices.GetRequiredService<IOptions<TokenHandlerOptions>>()).LoginAsync(_httpContext));

        Assert.Equal("/", result.Properties?.RedirectUri);
    }

    [Theory]
    [InlineData("?acr_values=example%20mfa&kc_idp_hint=partner&unused=ignored", "example mfa", "partner")]
    [InlineData("?ACR_VALUES=mfa", "mfa", null)]
    [InlineData("?acr_values=&kc_idp_hint=%20", null, null)]
    [InlineData("?acr_values=one&ACR_VALUES=two", null, null)]
    [InlineData("?returnUrl=/home&state=spoof&unused=ignored", null, null)]
    public async Task Authorize_CollectsOnlySingleApprovedParameters(string query, string? acr, string? provider)
    {
        UseOptions(new TokenHandlerOptions { AllowedOidcParameters = ["acr_values", "kc_idp_hint"] });
        _httpContext.Request.QueryString = new QueryString(query);
        var result = Assert.IsType<ChallengeHttpResult>(await new LoginService(
            _httpContext.RequestServices.GetRequiredService<IOptions<TokenHandlerOptions>>()).LoginAsync(_httpContext));

        Assert.Equal(acr, result.Properties!.GetParameter<string>("acr_values"));
        Assert.Equal(provider, result.Properties.GetParameter<string>("kc_idp_hint"));
        Assert.Equal((acr is null ? 0 : 1) + (provider is null ? 0 : 1), result.Properties.Parameters.Count);
        Assert.DoesNotContain(result.Properties.Items, item => item.Key != ".redirect");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Authorize_WithoutAllowedParameters_IgnoresQueryHints(bool nullAllowList)
    {
        if (nullAllowList)
            UseOptions(new TokenHandlerOptions { AllowedOidcParameters = null! });
        _httpContext.Request.QueryString = new QueryString("?acr_values=mfa&prompt=login");
        var result = Assert.IsType<ChallengeHttpResult>(await new LoginService(
            _httpContext.RequestServices.GetRequiredService<IOptions<TokenHandlerOptions>>()).LoginAsync(_httpContext));

        Assert.Empty(result.Properties!.Parameters);
    }

    [Fact]
    public async Task Logout_WithSession_RevokesTheRefreshTokenBeforeRemovingTheSession()
    {
        GivenSession("session-123");
        var calls = new List<string>();
        _tokenServiceMock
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

        _tokenServiceMock.Verify(
            service => service.RevokeRefreshTokenAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _sessionServiceMock.Verify(service => service.RemoveAsync("session-123", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Logout_WhenRevocationFails_StillRemovesTheSessionAndSignsOut()
    {
        GivenSession("session-123");
        _tokenServiceMock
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
        _tokenServiceMock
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
        _tokenServiceMock.Verify(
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
            _tokenServiceMock.Object,
            NullLogger<LogoutService>.Instance,
            _httpContext.RequestServices.GetRequiredService<IOptions<TokenHandlerOptions>>(),
            TestLockProvider.CreateSessionLocks()).LogoutAsync(_httpContext);
    }
}
