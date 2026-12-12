using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace AppForeach.TokenHandler.Controllers;

[ApiController]
[Route("[controller]")]
[NonController] // Kept for reference only: the Web SDK makes this assembly an application part of every host, so without it MVC would route it.
[Obsolete("Replaced by MapTokenHandlerEndpoints (Endpoints/TokenHandlerEndpoints.cs).")]
public class LegacyTokenHandlerController : ControllerBase
{
    private readonly ITokenStorageService _tokenStorage;

    public LegacyTokenHandlerController(ITokenStorageService tokenStorage)
    {
        _tokenStorage = tokenStorage;
    }

    [Route("authorize")]
    public IActionResult Authorize(string returnUrl = "/")
    {
        return Challenge(new AuthenticationProperties { RedirectUri = returnUrl }, "oidc");
    }

    [Route("logout")]
    public async Task<IActionResult> Logout()
    {
        if (HttpContext.Request.Cookies.TryGetValue(ConfigurationExtensions.AuthenticationCookieName, out var sessionId)
            && !string.IsNullOrWhiteSpace(sessionId))
        {
            await _tokenStorage.RemoveAsync(sessionId);
            Response.Cookies.Delete(ConfigurationExtensions.AuthenticationCookieName);
        }

        await HttpContext.SignOutAsync("Cookies");
        await HttpContext.SignOutAsync("oidc", new AuthenticationProperties
        {
            RedirectUri = "/"
        });

        return Redirect("/");
    }

    [Route("userinfo")]
    public IActionResult GetUserInfo()
    {
        return Ok("TBD");
    }
}
