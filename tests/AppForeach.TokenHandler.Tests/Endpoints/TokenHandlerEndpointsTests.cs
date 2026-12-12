using AppForeach.TokenHandler.Endpoints;
using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace AppForeach.TokenHandler.Tests.Endpoints;

public class TokenHandlerEndpointsTests
{
    private readonly Mock<IAuthenticationService> _authenticationServiceMock = new();
    private readonly Mock<ITokenStorageService> _tokenStorageServiceMock = new();
    private readonly DefaultHttpContext _httpContext;

    public TokenHandlerEndpointsTests()
    {
        _httpContext = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection()
                .AddSingleton(_authenticationServiceMock.Object)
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

    [Fact]
    public void Authorize_WithReturnUrl_ChallengesOidcAndReturnsToIt()
    {
        var result = TokenHandlerEndpoints.Authorize("/custom/path");

        Assert.Equal("oidc", Assert.Single(result.AuthenticationSchemes));
        Assert.Equal("/custom/path", result.Properties?.RedirectUri);
    }

    [Fact]
    public async Task Logout_SignsOutOfBothSchemes_AndRedirectsToRoot()
    {
        var result = await TokenHandlerEndpoints.Logout(_httpContext, _tokenStorageServiceMock.Object);

        Assert.Equal("/", result.Url);
        _authenticationServiceMock.Verify(
            service => service.SignOutAsync(_httpContext, "Cookies", null),
            Times.Once);
        _authenticationServiceMock.Verify(
            service => service.SignOutAsync(_httpContext, "oidc", It.Is<AuthenticationProperties>(p => p.RedirectUri == "/")),
            Times.Once);
    }

    [Fact]
    public async Task Logout_WithSessionCookie_RemovesSessionAndDeletesCookie()
    {
        _httpContext.Request.Headers.Cookie = $"{ConfigurationExtensions.AuthenticationCookieName}=session-123";

        await TokenHandlerEndpoints.Logout(_httpContext, _tokenStorageServiceMock.Object);

        _tokenStorageServiceMock.Verify(
            storage => storage.RemoveAsync("session-123", It.IsAny<CancellationToken>()),
            Times.Once);
        Assert.Contains(
            _httpContext.Response.Headers.SetCookie,
            cookie => cookie!.StartsWith($"{ConfigurationExtensions.AuthenticationCookieName}=;"));
    }

    [Fact]
    public async Task Logout_WithoutSessionCookie_LeavesStorageAndCookiesAlone()
    {
        await TokenHandlerEndpoints.Logout(_httpContext, _tokenStorageServiceMock.Object);

        _tokenStorageServiceMock.Verify(
            storage => storage.RemoveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        Assert.Equal(0, _httpContext.Response.Headers.SetCookie.Count);
    }

    [Fact]
    public void UserInfo_ReturnsPlaceholder()
    {
        var result = TokenHandlerEndpoints.UserInfo();

        Assert.Equal("TBD", result.Value);
    }
}
