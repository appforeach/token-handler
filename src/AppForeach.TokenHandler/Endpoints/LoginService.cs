using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;

namespace AppForeach.TokenHandler.Services;

/// <summary>Starts the login flow for the current request.</summary>
public interface ILoginService
{
    Task<IResult> LoginAsync(HttpContext httpContext);
}

public class LoginService : ILoginService
{
    private const string OidcScheme = "oidc";
    private const string Home = "/";

    /// <summary>Starts the OIDC code flow; <c>OnTokenValidated</c> creates the session when Keycloak redirects back.</summary>
    public Task<IResult> LoginAsync(HttpContext httpContext)
    {
        var returnUrl = httpContext.Request.Query["returnUrl"].FirstOrDefault();
        var properties = new AuthenticationProperties
        {
            // Only paths on this site, so the login can't be used to send the user somewhere else.
            RedirectUri = IsLocalUrl(returnUrl) ? returnUrl : Home
        };

        return Task.FromResult<IResult>(TypedResults.Challenge(properties, [OidcScheme]));
    }

    /// <summary>A path on this site (<c>/...</c>), not a protocol-relative (<c>//host</c>, <c>/\host</c>) or absolute URL.</summary>
    internal static bool IsLocalUrl(string? url)
    {
        if (string.IsNullOrEmpty(url) || url[0] != '/')
        {
            return false;
        }

        if (url.Length == 1)
        {
            return true;
        }

        return url[1] != '/' && url[1] != '\\' && !url.Any(char.IsControl);
    }
}

