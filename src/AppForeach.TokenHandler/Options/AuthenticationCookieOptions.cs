using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;

namespace AppForeach.TokenHandler.Options;

/// <summary>Session cookie name and authentication cookie settings used by the token handler.</summary>
public sealed class AuthenticationCookieOptions : CookieAuthenticationOptions
{
    /// <summary>Name of the opaque session cookie. Defaults to <c>session-id</c>.</summary>
    public string Name { get; set; } = "session-id";

    public AuthenticationCookieOptions()
    {
        Cookie.SecurePolicy = CookieSecurePolicy.Always;
        Cookie.HttpOnly = true;
        Cookie.SameSite = SameSiteMode.Lax;
        Cookie.Path = "/";
    }
}
