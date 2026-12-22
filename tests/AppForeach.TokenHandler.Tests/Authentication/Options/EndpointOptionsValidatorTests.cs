using AppForeach.TokenHandler.Configuration;
using AppForeach.TokenHandler.Authentication.Options;

namespace AppForeach.TokenHandler.Tests.Authentication.Options;

public class EndpointOptionsValidatorTests
{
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
}
