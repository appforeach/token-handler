using AppForeach.TokenHandler.Configuration;

namespace AppForeach.TokenHandler.Tests.Authentication.Options;

public class EndpointOptionsTests
{
    [Fact]
    public void EndpointOptions_DefaultToTheTokenHandlerRoutes()
    {
        var options = new TokenHandlerOptions();

        options.EndpointOptions.ShouldNotBeNull();
        options.EndpointOptions.RoutePrefix.ShouldBe("/TokenHandler");
        options.EndpointOptions.LoginPath.ShouldBe("login");
        options.EndpointOptions.LogoutPath.ShouldBe("logout");
        options.EndpointOptions.UserInfoPath.ShouldBe("userinfo");
    }
}
