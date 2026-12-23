using AppForeach.TokenHandler.Authentication.Options;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;

namespace AppForeach.TokenHandler.Tests.Authentication.Options;

public class OidcOptionsValidatorTests
{
    [Fact]
    public void OidcOptionsValidator_ReportsAllMissingRequiredSettings()
    {
        var result = new OidcOptionsValidator().Validate(Microsoft.Extensions.Options.Options.DefaultName, new OpenIdConnectOptions());

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("ConfigureOidcOptions.Authority", Case.Sensitive);
        result.FailureMessage.ShouldContain("ConfigureOidcOptions.ClientId", Case.Sensitive);
        result.FailureMessage.ShouldContain("ConfigureOidcOptions.ClientSecret", Case.Sensitive);
    }
}
