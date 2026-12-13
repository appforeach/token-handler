using Microsoft.AspNetCore.Authentication.JwtBearer;
using AppForeach.TokenHandler.Extensions;
using Microsoft.AspNetCore.Http;

namespace AppForeach.TokenHandler.Tests.Extensions;

public class HttpContextExtensionsTests
{
    [Fact]
    public void SetBearerToken_SetsStandardAuthorizationHeader()
    {
        var context = new DefaultHttpContext();

        context.SetBearerToken("access-token");

        Assert.Equal(JwtBearerDefaults.AuthenticationScheme + " access-token", context.Request.Headers.Authorization.ToString());
    }
}
