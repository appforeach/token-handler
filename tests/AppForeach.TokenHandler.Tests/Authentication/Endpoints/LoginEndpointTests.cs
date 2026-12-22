using AppForeach.TokenHandler.Authentication.Endpoints;
using AppForeach.TokenHandler.Configuration.Options;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;

namespace AppForeach.TokenHandler.Tests.Authentication.Endpoints;

public class LoginEndpointTests
{
    private readonly Mock<IAuthenticationService> _authenticationServiceMock = new();
    private readonly DefaultHttpContext _httpContext;

    public LoginEndpointTests()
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
        var result = Assert.IsType<ChallengeHttpResult>(await new LoginEndpoint(_httpContext.RequestServices.GetRequiredService<IOptions<TokenHandlerOptions>>()).LoginAsync(_httpContext));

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
        var result = Assert.IsType<ChallengeHttpResult>(await new LoginEndpoint(_httpContext.RequestServices.GetRequiredService<IOptions<TokenHandlerOptions>>()).LoginAsync(_httpContext));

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
        var result = Assert.IsType<ChallengeHttpResult>(await new LoginEndpoint(_httpContext.RequestServices.GetRequiredService<IOptions<TokenHandlerOptions>>()).LoginAsync(_httpContext));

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
        var result = Assert.IsType<ChallengeHttpResult>(await new LoginEndpoint(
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
        var result = Assert.IsType<ChallengeHttpResult>(await new LoginEndpoint(
            _httpContext.RequestServices.GetRequiredService<IOptions<TokenHandlerOptions>>()).LoginAsync(_httpContext));

        Assert.Equal(expected, result.Properties?.RedirectUri);
    }

    [Fact]
    public async Task Authorize_WithInvalidPrefix_IgnoresItAndChecksRemainingPrefixes()
    {
        UseOptions(new TokenHandlerOptions { AllowedRedirectUrls = ["https://evil.example/*", "https://frontend.example/app"] });
        _httpContext.Request.QueryString = QueryString.Create("returnUrl", "https://frontend.example/app/orders");
        var service = new LoginEndpoint(_httpContext.RequestServices.GetRequiredService<IOptions<TokenHandlerOptions>>());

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
        var result = Assert.IsType<ChallengeHttpResult>(await new LoginEndpoint(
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
        var result = Assert.IsType<ChallengeHttpResult>(await new LoginEndpoint(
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
        var result = Assert.IsType<ChallengeHttpResult>(await new LoginEndpoint(
            _httpContext.RequestServices.GetRequiredService<IOptions<TokenHandlerOptions>>()).LoginAsync(_httpContext));

        Assert.Empty(result.Properties!.Parameters);
    }

    private void UseOptions(TokenHandlerOptions options)
    {
        _httpContext.RequestServices = new ServiceCollection()
            .AddSingleton(_authenticationServiceMock.Object)
            .AddSingleton(Microsoft.Extensions.Options.Options.Create(options))
            .BuildServiceProvider();
    }
}
