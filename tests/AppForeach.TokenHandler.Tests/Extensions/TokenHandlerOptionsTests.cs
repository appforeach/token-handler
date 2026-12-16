using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Options.Validators;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Tests.Extensions;

public class TokenHandlerOptionsTests
{
    [Fact]
    public void SessionCookieName_DefaultsToSessionId()
    {
        var options = new TokenHandlerOptions();

        Assert.Equal("session-id", options.AuthenticationCookieName);
        Assert.True(options.CookieOptions.Cookie.HttpOnly);
        Assert.Equal(Microsoft.AspNetCore.Http.CookieSecurePolicy.Always, options.CookieOptions.Cookie.SecurePolicy);
        Assert.Equal(Microsoft.AspNetCore.Http.SameSiteMode.Lax, options.CookieOptions.Cookie.SameSite);
        Assert.Equal(TimeSpan.FromDays(14), options.CookieOptions.ExpireTimeSpan);
        Assert.Null(options.CookieOptions.Cookie.MaxAge);
        Assert.True(options.CookieOptions.SlidingExpiration);
    }

    [Fact]
    public void RefreshWindow_DefaultsToFiveMinutes()
    {
        var options = new TokenHandlerOptions();

        Assert.Equal(TimeSpan.FromMinutes(5), options.AccessTokenOptions.RefreshBeforeExpirationInMinutes);
        Assert.NotNull(options.CacheOptions);
        Assert.NotNull(options.AccessTokenOptions);
        Assert.NotNull(options.RefreshTokenOptions);
        Assert.Equal(TimeSpan.Zero, options.RefreshTokenOptions.AbsoluteExpirationInMinutes);
    }

    [Fact]
    public void PostLogoutRedirectUri_DefaultsToRoot()
    {
        Assert.Equal("/", new TokenHandlerOptions().PostLogoutRedirectUri);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/signed-out")]
    [InlineData("https://localhost:3000/")]
    [InlineData("http://localhost:3000")]
    public void PostLogoutRedirectUriValidator_AcceptsALocalPathOrAnAbsoluteHttpUrl(string uri)
    {
        var options = CreateValidOptions();
        options.PostLogoutRedirectUri = uri;

        var result = new PostLogoutRedirectUriValidator().Validate(Microsoft.Extensions.Options.Options.DefaultName, options);

        Assert.True(result.Succeeded);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("//evil.test")]
    [InlineData("/\\evil.test")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://files.test/")]
    [InlineData("signed-out")]
    public void PostLogoutRedirectUriValidator_RejectsAnInvalidUri(string uri)
    {
        var options = CreateValidOptions();
        options.PostLogoutRedirectUri = uri;

        var result = new PostLogoutRedirectUriValidator().Validate(Microsoft.Extensions.Options.Options.DefaultName, options);
        Assert.True(result.Failed);
        Assert.Contains("TokenHandlerOptions.PostLogoutRedirectUri", result.FailureMessage);
    }

    private static TokenHandlerOptions CreateValidOptions() => new()
    {
        CacheOptions = { RedisConnectionString = "redis.example:6379" },
        ConfigureOidcOptions = oidcOptions =>
        {
            oidcOptions.Authority = "https://idp.example/realms/test";
            oidcOptions.ClientId = "test-client";
            oidcOptions.ClientSecret = "test-secret";
        }
    };

    [Fact]
    public void EndpointOptions_DefaultToTheTokenHandlerRoutes()
    {
        var options = new TokenHandlerOptions();

        Assert.NotNull(options.EndpointOptions);
        Assert.Equal("/TokenHandler", options.EndpointOptions.RoutePrefix);
        Assert.Equal("authorize", options.EndpointOptions.AuthorizePath);
        Assert.Equal("logout", options.EndpointOptions.LogoutPath);
        Assert.Equal("userinfo", options.EndpointOptions.UserInfoPath);
    }

    [Fact]
    public void EndpointOptionsValidator_AcceptsDefaultRoutes()
    {
        var result = new EndpointOptionsValidator().Validate(Microsoft.Extensions.Options.Options.DefaultName, new EndpointOptions());

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void EndpointOptionsValidator_RejectsClashingPaths()
    {
        var options = new EndpointOptions { LogoutPath = "/AUTHORIZE/" };

        var result = new EndpointOptionsValidator().Validate(Microsoft.Extensions.Options.Options.DefaultName, options);

        Assert.True(result.Failed);
        Assert.Contains("AuthorizePath and TokenHandlerOptions.EndpointOptions.LogoutPath", result.FailureMessage);
    }

    [Fact]
    public void CacheOptionsValidator_ReportsMissingRedisConnectionString()
    {
        var result = new CacheOptionsValidator().Validate(Microsoft.Extensions.Options.Options.DefaultName, new TokenHandlerOptions());

        Assert.True(result.Failed);
        Assert.Contains("Redis:ConnectionString", result.FailureMessage);
    }

    [Fact]
    public void OidcOptionsValidator_ReportsAllMissingRequiredSettings()
    {
        var result = new OidcOptionsValidator().Validate(Microsoft.Extensions.Options.Options.DefaultName, new TokenHandlerOptions());

        Assert.True(result.Failed);
        Assert.Contains("ConfigureOidcOptions.Authority", result.FailureMessage);
        Assert.Contains("ConfigureOidcOptions.ClientId", result.FailureMessage);
        Assert.Contains("ConfigureOidcOptions.ClientSecret", result.FailureMessage);
    }
}
