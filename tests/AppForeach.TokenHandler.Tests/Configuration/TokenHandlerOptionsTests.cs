using AppForeach.TokenHandler.Configuration;

namespace AppForeach.TokenHandler.Tests.Configuration;

public class TokenHandlerOptionsTests
{
    [Fact]
    public void RefreshWindow_DefaultsToFiveMinutes()
    {
        var options = new TokenHandlerOptions();

        options.AccessTokenOptions.RefreshBeforeExpirationInMinutes.ShouldBe(TimeSpan.FromMinutes(5));
        options.CacheOptions.ShouldNotBeNull();
        options.AccessTokenOptions.ShouldNotBeNull();
        options.RefreshTokenOptions.ShouldNotBeNull();
        options.RefreshTokenOptions.AbsoluteExpirationInMinutes.ShouldBe(TimeSpan.Zero);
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

        result.Succeeded.ShouldBe(valid);
        if (!valid)
            result.FailureMessage.ShouldNotBeNull().ShouldContain("RefreshTokenOptions.AbsoluteExpirationInMinutes", Case.Sensitive);
    }

    [Fact]
    public void PostLogoutRedirectUri_DefaultsToRoot()
    {
        new TokenHandlerOptions().PostLogoutRedirectUri.ShouldBe("/");
    }

    [Fact]
    public void PostLogoutRedirectUri_InvalidValueFailsTokenHandlerOptionsValidation()
    {
        var options = CreateValidOptions();
        options.PostLogoutRedirectUri = "//evil.example";

        var result = new TokenHandlerOptionsValidator(new(), new(), new(), new()).Validate(null, options);

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("TokenHandlerOptions.PostLogoutRedirectUri", Case.Sensitive);
    }

    [Fact]
    public void NullOptionalAllowLists_AreAccepted()
    {
        var options = CreateValidOptions();
        options.AllowedRedirectUrls = null!;
        options.AllowedOidcParameters = null!;

        new TokenHandlerOptionsValidator(new(), new(), new(), new()).Validate(null, options).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public void LoginFailureRedirectUri_DefaultsToNull()
    {
        new TokenHandlerOptions().LoginFailureRedirectUri.ShouldBeNull();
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

        result.Succeeded.ShouldBeTrue();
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

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("TokenHandlerOptions.LoginFailureRedirectUri", Case.Sensitive);
    }

    [Fact]
    public void AllowedRedirectUrls_DefaultsToEmpty() =>
        new TokenHandlerOptions().AllowedRedirectUrls.ShouldBeEmpty();

    [Theory]
    [InlineData("https://frontend.example/app")]
    [InlineData("http://localhost:3000")]
    [InlineData("https://FRONTEND.example:443/")]
    public void AllowedRedirectUrls_AcceptsAbsolutePrefixes(string prefix)
    {
        var options = CreateValidOptions();
        options.AllowedRedirectUrls = [prefix];
        new TokenHandlerOptionsValidator(new(), new(), new(), new()).Validate(null, options).Succeeded.ShouldBeTrue();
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
        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("AllowedRedirectUrls[0]", Case.Sensitive);
    }

    [Fact]
    public void AllowedOidcParameters_DefaultsToEmpty() =>
        new TokenHandlerOptions().AllowedOidcParameters.ShouldBeEmpty();

    [Fact]
    public void AllowedOidcParameters_AcceptsAuthenticationHints()
    {
        var options = CreateValidOptions();
        options.AllowedOidcParameters = ["acr_values", "prompt", "kc_idp_hint", "custom.param-1"];
        new TokenHandlerOptionsValidator(new(), new(), new(), new()).Validate(null, options).Succeeded.ShouldBeTrue();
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
        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("AllowedOidcParameters[0]", Case.Sensitive);
    }

    [Fact]
    public void AllowedOidcParameters_RejectsCaseInsensitiveDuplicates()
    {
        var options = CreateValidOptions();
        options.AllowedOidcParameters = ["acr_values", "ACR_VALUES"];
        var result = new TokenHandlerOptionsValidator(new(), new(), new(), new()).Validate(null, options);
        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("AllowedOidcParameters[1]", Case.Sensitive);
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
}
