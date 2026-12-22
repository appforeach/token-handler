using AppForeach.TokenHandler.Authentication.Options;
using AppForeach.TokenHandler.Caching.Options;
using AppForeach.TokenHandler.Configuration.Options;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Tests.Configuration.Options;

public class TokenHandlerOptionsTests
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

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(480, true)]
    public void AbsoluteExpiration_ValidatesDuration(int minutes, bool valid)
    {
        var options = CreateValidOptions();
        options.RefreshTokenOptions.AbsoluteExpirationInMinutes = TimeSpan.FromMinutes(minutes);

        var result = new TokenHandlerOptionsValidator(new(), new(), new(), new()).Validate(null, options);

        Assert.Equal(valid, result.Succeeded);
        if (!valid)
            Assert.Contains("RefreshTokenOptions.AbsoluteExpirationInMinutes", result.FailureMessage);
    }

    [Fact]
    public void PostLogoutRedirectUri_DefaultsToRoot()
    {
        Assert.Equal("/", new TokenHandlerOptions().PostLogoutRedirectUri);
    }

    [Fact]
    public void PostLogoutRedirectUri_InvalidValueFailsTokenHandlerOptionsValidation()
    {
        var options = CreateValidOptions();
        options.PostLogoutRedirectUri = "//evil.example";

        var result = new TokenHandlerOptionsValidator(new(), new(), new(), new()).Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("TokenHandlerOptions.PostLogoutRedirectUri", result.FailureMessage);
    }

    [Fact]
    public void NullOptionalAllowLists_AreAccepted()
    {
        var options = CreateValidOptions();
        options.AllowedRedirectUrls = null!;
        options.AllowedOidcParameters = null!;

        Assert.True(new TokenHandlerOptionsValidator(new(), new(), new(), new()).Validate(null, options).Succeeded);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/signed-out")]
    [InlineData("https://localhost:3000/")]
    [InlineData("http://localhost:3000")]
    public void PostLogoutRedirectUriValidator_AcceptsALocalPathOrAnAbsoluteHttpUrl(string uri)
    {
        var result = new RedirectUriValidator().Validate(uri, nameof(TokenHandlerOptions.PostLogoutRedirectUri));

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
        var result = new RedirectUriValidator().Validate(uri, nameof(TokenHandlerOptions.PostLogoutRedirectUri));
        Assert.True(result.Failed);
        Assert.Contains("TokenHandlerOptions.PostLogoutRedirectUri", result.FailureMessage);
    }

    [Fact]
    public void LoginFailureRedirectUri_DefaultsToNull()
    {
        Assert.Null(new TokenHandlerOptions().LoginFailureRedirectUri);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("/")]
    [InlineData("/login-error")]
    [InlineData("https://frontend.example/login-error?reason=login_failed")]
    [InlineData("http://localhost:3000")]
    public void LoginFailureRedirectUri_AcceptsNullOrAValidRedirect(string? uri)
    {
        var options = CreateValidOptions();
        options.LoginFailureRedirectUri = uri;
        var validator = new TokenHandlerOptionsValidator(new(), new(), new(), new());

        var result = validator.Validate(Microsoft.Extensions.Options.Options.DefaultName, options);

        Assert.True(result.Succeeded);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("login-error")]
    [InlineData("//evil.test")]
    [InlineData("/\\evil.test")]
    [InlineData("/login-error\r\n")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://files.test/")]
    public void LoginFailureRedirectUri_RejectsAnInvalidRedirect(string uri)
    {
        var options = CreateValidOptions();
        options.LoginFailureRedirectUri = uri;
        var validator = new TokenHandlerOptionsValidator(new(), new(), new(), new());

        var result = validator.Validate(Microsoft.Extensions.Options.Options.DefaultName, options);

        Assert.True(result.Failed);
        Assert.Contains("TokenHandlerOptions.LoginFailureRedirectUri", result.FailureMessage);
    }

    [Fact]
    public void AllowedRedirectUrls_DefaultsToEmpty() =>
        Assert.Empty(new TokenHandlerOptions().AllowedRedirectUrls);

    [Theory]
    [InlineData("https://frontend.example/app")]
    [InlineData("http://localhost:3000")]
    [InlineData("https://FRONTEND.example:443/")]
    public void AllowedRedirectUrls_AcceptsAbsolutePrefixes(string prefix)
    {
        var options = CreateValidOptions();
        options.AllowedRedirectUrls = [prefix];
        Assert.True(new TokenHandlerOptionsValidator(new(), new(), new(), new()).Validate(null, options).Succeeded);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/app")]
    [InlineData("//frontend.example")]
    [InlineData("https://*.example")]
    [InlineData("ftp://frontend.example")]
    [InlineData("https://frontend.example?")]
    [InlineData("https://frontend.example#")]
    [InlineData("https://user@frontend.example")]
    [InlineData("https://frontend.example/app/%2e%2e")]
    [InlineData("https://frontend.example/app/%2f")]
    [InlineData("https://frontend.example/app/%zz")]
    public void AllowedRedirectUrls_RejectsInvalidPrefixes(string? prefix)
    {
        var options = CreateValidOptions();
        options.AllowedRedirectUrls = [prefix!];
        var result = new TokenHandlerOptionsValidator(new(), new(), new(), new()).Validate(null, options);
        Assert.True(result.Failed);
        Assert.Contains("AllowedRedirectUrls[0]", result.FailureMessage);
    }

    [Fact]
    public void AllowedOidcParameters_DefaultsToEmpty() =>
        Assert.Empty(new TokenHandlerOptions().AllowedOidcParameters);

    [Fact]
    public void AllowedOidcParameters_AcceptsAuthenticationHints()
    {
        var options = CreateValidOptions();
        options.AllowedOidcParameters = ["acr_values", "prompt", "kc_idp_hint", "custom.param-1"];
        Assert.True(new TokenHandlerOptionsValidator(new(), new(), new(), new()).Validate(null, options).Succeeded);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("bad name")]
    [InlineData("bad&name")]
    [InlineData("nónascii")]
    [InlineData("redirect_uri")]
    [InlineData("STATE")]
    [InlineData("scope")]
    [InlineData("request_uri")]
    [InlineData("client_secret")]
    [InlineData("returnUrl")]
    [InlineData("code_challenge")]
    [InlineData("id_token_hint")]
    public void AllowedOidcParameters_RejectsInvalidOrReservedNames(string? name)
    {
        var options = CreateValidOptions();
        options.AllowedOidcParameters = [name!];
        var result = new TokenHandlerOptionsValidator(new(), new(), new(), new()).Validate(null, options);
        Assert.True(result.Failed);
        Assert.Contains("AllowedOidcParameters[0]", result.FailureMessage);
    }

    [Fact]
    public void AllowedOidcParameters_RejectsCaseInsensitiveDuplicates()
    {
        var options = CreateValidOptions();
        options.AllowedOidcParameters = ["acr_values", "ACR_VALUES"];
        var result = new TokenHandlerOptionsValidator(new(), new(), new(), new()).Validate(null, options);
        Assert.True(result.Failed);
        Assert.Contains("AllowedOidcParameters[1]", result.FailureMessage);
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
        Assert.Equal("login", options.EndpointOptions.LoginPath);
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
        var options = new EndpointOptions { LogoutPath = "/LOGIN/" };

        var result = new EndpointOptionsValidator().Validate(Microsoft.Extensions.Options.Options.DefaultName, options);

        Assert.True(result.Failed);
        Assert.Contains("LoginPath and TokenHandlerOptions.EndpointOptions.LogoutPath", result.FailureMessage);
    }

    [Fact]
    public void CacheOptionsValidator_ReportsMissingRedisConnectionString()
    {
        var result = new CacheOptionsValidator().Validate(Microsoft.Extensions.Options.Options.DefaultName, new CacheOptions());

        Assert.True(result.Failed);
        Assert.Contains("Redis:ConnectionString", result.FailureMessage);
    }

    [Fact]
    public void OidcOptionsValidator_ReportsAllMissingRequiredSettings()
    {
        var result = new OidcOptionsValidator().Validate(Microsoft.Extensions.Options.Options.DefaultName, new OpenIdConnectOptions());

        Assert.True(result.Failed);
        Assert.Contains("ConfigureOidcOptions.Authority", result.FailureMessage);
        Assert.Contains("ConfigureOidcOptions.ClientId", result.FailureMessage);
        Assert.Contains("ConfigureOidcOptions.ClientSecret", result.FailureMessage);
    }
}
