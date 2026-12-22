using AppForeach.TokenHandler.Configuration.Options;

namespace AppForeach.TokenHandler.Tests.Authentication.Options;

public class EndpointOptionsTests
{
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
}
