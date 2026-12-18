using Microsoft.AspNetCore.Http;

namespace AppForeach.TokenHandler.Services;

/// <summary>Starts the login flow for the current request.</summary>
public interface ILoginService
{
    Task<IResult> LoginAsync(HttpContext httpContext, string? returnUrl);
}
