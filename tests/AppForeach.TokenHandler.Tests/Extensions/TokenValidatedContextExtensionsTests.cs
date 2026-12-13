using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Extensions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System.Security.Claims;

namespace AppForeach.TokenHandler.Tests.Extensions;

public class TokenValidatedContextExtensionsTests
{
    [Fact]
    public void SetCookie_UsesDefaultCookieSettings()
    {
        var options = new TokenHandlerOptions();
        var context = CreateContext(options);

        context.SetCookie("session-123");

        var cookie = Assert.Single(context.HttpContext.Response.Headers.SetCookie);
        Assert.StartsWith("session-id=session-123", cookie);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SetCookie_UsesConfiguredCookieSettings()
    {
        var options = new TokenHandlerOptions
        {
            AuthenticationCookieName = "custom-session",
            CookieOptions = new CookieOptions
            {
                HttpOnly = false,
                Secure = false,
                SameSite = SameSiteMode.Strict,
                Path = "/custom"
            }
        };
        var context = CreateContext(options);

        context.SetCookie("session-456");

        var cookie = Assert.Single(context.HttpContext.Response.Headers.SetCookie);
        Assert.StartsWith("custom-session=session-456", cookie);
        Assert.Contains("path=/custom", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secure", cookie, StringComparison.OrdinalIgnoreCase);
    }

    private static TokenValidatedContext CreateContext(TokenHandlerOptions tokenHandlerOptions)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IOptions<TokenHandlerOptions>>(Microsoft.Extensions.Options.Options.Create(tokenHandlerOptions));
        var serviceProvider = services.BuildServiceProvider();
        var httpContext = new DefaultHttpContext { RequestServices = serviceProvider };
        var context = new TokenValidatedContext(
            httpContext,
            new AuthenticationScheme("oidc", "oidc", typeof(OpenIdConnectHandler)),
            new OpenIdConnectOptions(),
            new ClaimsPrincipal(),
            new AuthenticationProperties());

        return context;
    }
}
