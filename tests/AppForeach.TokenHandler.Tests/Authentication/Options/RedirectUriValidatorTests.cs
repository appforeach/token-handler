using AppForeach.TokenHandler.Authentication.Options;
using AppForeach.TokenHandler.Configuration.Options;

namespace AppForeach.TokenHandler.Tests.Authentication.Options;

public class RedirectUriValidatorTests
{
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
}
