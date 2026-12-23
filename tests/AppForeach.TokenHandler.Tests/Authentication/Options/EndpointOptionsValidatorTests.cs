using AppForeach.TokenHandler.Configuration;
using AppForeach.TokenHandler.Authentication.Options;

namespace AppForeach.TokenHandler.Tests.Authentication.Options;

public class EndpointOptionsValidatorTests
{
    [Fact]
    public void EndpointOptionsValidator_AcceptsDefaultRoutes()
    {
        var result = new EndpointOptionsValidator().Validate(Microsoft.Extensions.Options.Options.DefaultName, new EndpointOptions());

        result.Succeeded.ShouldBeTrue();
    }

    [Fact]
    public void EndpointOptionsValidator_RejectsClashingPaths()
    {
        var options = new EndpointOptions { LogoutPath = "/LOGIN/" };

        var result = new EndpointOptionsValidator().Validate(Microsoft.Extensions.Options.Options.DefaultName, options);

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("LoginPath and TokenHandlerOptions.EndpointOptions.LogoutPath", Case.Sensitive);
    }
}
