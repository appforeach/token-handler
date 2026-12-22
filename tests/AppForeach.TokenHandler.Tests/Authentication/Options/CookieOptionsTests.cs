using AppForeach.TokenHandler.Configuration.Options;

namespace AppForeach.TokenHandler.Tests.Authentication.Options;

public class CookieOptionsTests
{
    [Fact]
    public void SessionCookieName_DefaultsToSessionId()
    {
        var options = new TokenHandlerOptions();

        Assert.Equal("session-id", options.CookieOptions.Name);
        Assert.True(options.CookieOptions.Cookie.HttpOnly);
        Assert.Equal(Microsoft.AspNetCore.Http.CookieSecurePolicy.Always, options.CookieOptions.Cookie.SecurePolicy);
        Assert.Equal(Microsoft.AspNetCore.Http.SameSiteMode.Lax, options.CookieOptions.Cookie.SameSite);
        Assert.Equal(TimeSpan.FromDays(14), options.CookieOptions.ExpireTimeSpan);
        Assert.Null(options.CookieOptions.Cookie.MaxAge);
        Assert.True(options.CookieOptions.SlidingExpiration);
    }
}
