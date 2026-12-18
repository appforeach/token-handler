using Microsoft.AspNetCore.Http;

namespace AppForeach.TokenHandler.Services;

/// <summary>Ends the current token handler session.</summary>
public interface ILogoutService
{
    Task<IResult> LogoutAsync(HttpContext httpContext);
}
