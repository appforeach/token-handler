using AppForeach.TokenHandler.Sessions.Extensions;
using Microsoft.AspNetCore.Authentication.JwtBearer;

namespace AppForeach.TokenHandler.Tests.Sessions.Extensions;

public class HttpContextExtensionsTests
{
    [Fact]
    public void SetBearerToken_SetsStandardAuthorizationHeader()
    {
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();

        context.SetBearerToken("access-token");

        Assert.Equal(JwtBearerDefaults.AuthenticationScheme + " access-token", context.Request.Headers.Authorization.ToString());
    }
}
