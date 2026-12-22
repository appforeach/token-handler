using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;

namespace AppForeach.TokenHandler.Sessions.Extensions;

public static class HttpContextExtensions
{
    public static void SetBearerToken(this HttpContext context, string accessToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(accessToken);

        context.Request.Headers.Authorization = new AuthenticationHeaderValue(JwtBearerDefaults.AuthenticationScheme, accessToken).ToString();
    }
}
