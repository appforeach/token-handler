using AppForeach.TokenHandler.Authentication.Options;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;

namespace AppForeach.TokenHandler.Tests.Authentication.Options;

public class OidcOptionsValidatorTests
{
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
