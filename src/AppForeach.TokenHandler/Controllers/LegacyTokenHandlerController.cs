using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Controllers;

[ApiController]
[Route("[controller]")]
[NonController] // Kept for reference only: the Web SDK makes this assembly an application part of every host, so without it MVC would route it.
[Obsolete("Replaced by the endpoints UseTokenHandler maps (Endpoints/TokenHandlerEndpoints.cs).")]
public class LegacyTokenHandlerController : ControllerBase
{
    private readonly ITokenStorageService _tokenStorage;
    private readonly TokenHandlerOptions _tokenHandlerOptions;

    public LegacyTokenHandlerController(ITokenStorageService tokenStorage, IOptions<TokenHandlerOptions> tokenHandlerOptions)
    {
        _tokenStorage = tokenStorage;
        _tokenHandlerOptions = tokenHandlerOptions.Value;
    }

    [Route("authorize")]
    public IActionResult Authorize(string returnUrl = "/")
    {
        return Challenge(new AuthenticationProperties { RedirectUri = returnUrl }, "oidc");
    }

    [Route("logout")]
    public async Task<IActionResult> Logout()
    {
        if (HttpContext.Request.Cookies.TryGetValue(_tokenHandlerOptions.AuthenticationCookieName, out var sessionId)
            && !string.IsNullOrWhiteSpace(sessionId))
        {
            await _tokenStorage.RemoveAsync(sessionId);
            Response.Cookies.Delete(_tokenHandlerOptions.AuthenticationCookieName);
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
