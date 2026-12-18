using Microsoft.AspNetCore.Http;

namespace AppForeach.TokenHandler.Services;

/// <summary>Returns user information for the authenticated token handler session.</summary>
public interface IUserInfoService
{
    Task<IResult> GetUserInfoAsync(HttpContext httpContext);
}
