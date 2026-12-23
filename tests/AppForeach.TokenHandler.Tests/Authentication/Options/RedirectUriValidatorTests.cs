using AppForeach.TokenHandler.Authentication.Options;
using AppForeach.TokenHandler.Configuration;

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

        result.Succeeded.ShouldBeTrue();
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
        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("TokenHandlerOptions.PostLogoutRedirectUri", Case.Sensitive);
    }
}
