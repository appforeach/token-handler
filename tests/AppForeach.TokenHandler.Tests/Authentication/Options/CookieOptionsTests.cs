using AppForeach.TokenHandler.Configuration;

namespace AppForeach.TokenHandler.Tests.Authentication.Options;

public class CookieOptionsTests
{
    [Fact]
    public void SessionCookieName_DefaultsToSessionId()
    {
        var options = new TokenHandlerOptions();

        options.CookieOptions.Name.ShouldBe("session-id");
        options.CookieOptions.Cookie.HttpOnly.ShouldBeTrue();
        options.CookieOptions.Cookie.SecurePolicy.ShouldBe(Microsoft.AspNetCore.Http.CookieSecurePolicy.Always);
        options.CookieOptions.Cookie.SameSite.ShouldBe(Microsoft.AspNetCore.Http.SameSiteMode.Lax);
        options.CookieOptions.ExpireTimeSpan.ShouldBe(TimeSpan.FromDays(14));
        options.CookieOptions.Cookie.MaxAge.ShouldBeNull();
        options.CookieOptions.SlidingExpiration.ShouldBeTrue();
    }
}
