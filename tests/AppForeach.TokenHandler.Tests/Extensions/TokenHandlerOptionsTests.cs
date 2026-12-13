using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Extensions;

namespace AppForeach.TokenHandler.Tests.Extensions;

using Microsoft.AspNetCore.Http;

public class TokenHandlerOptionsTests
{
    [Fact]
    public void SessionCookieOptions_DefaultToSecureValues()
    {
        var options = new TokenHandlerOptions();

        Assert.Equal("session-id", options.AuthenticationCookieName);
        Assert.True(options.CookieOptions.HttpOnly);
        Assert.True(options.CookieOptions.Secure);
        Assert.Equal(SameSiteMode.Lax, options.CookieOptions.SameSite);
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
}
