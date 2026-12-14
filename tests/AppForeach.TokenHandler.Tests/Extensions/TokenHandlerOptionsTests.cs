using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Extensions;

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
    public void ValidateRequiredOptions_AcceptsALocalPathOrAnAbsoluteHttpUrl(string uri)
    {
        var options = CreateValidOptions();
        options.PostLogoutRedirectUri = uri;

        options.ValidateRequiredOptions();
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("//evil.test")]
    [InlineData("/\\evil.test")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://files.test/")]
    [InlineData("signed-out")]
    public void ValidateRequiredOptions_RejectsAnInvalidPostLogoutRedirectUri(string uri)
    {
        var options = CreateValidOptions();
        options.PostLogoutRedirectUri = uri;

        var exception = Assert.Throws<InvalidOperationException>(options.ValidateRequiredOptions);
        Assert.Contains("TokenHandlerOptions.PostLogoutRedirectUri", exception.Message);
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
}
