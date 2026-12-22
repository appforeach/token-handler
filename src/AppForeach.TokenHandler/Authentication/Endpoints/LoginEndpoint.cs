using AppForeach.TokenHandler.Authentication.Options;
using AppForeach.TokenHandler.Configuration.Options;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;

namespace AppForeach.TokenHandler.Authentication.Endpoints;

/// <summary>Starts the login flow for the current request.</summary>
public interface ILoginEndpoint
{
    Task<IResult> LoginAsync(HttpContext httpContext);
}

public class LoginEndpoint(IOptions<TokenHandlerOptions> options) : ILoginEndpoint
{
    private const string Home = "/";

    /// <summary>Starts the OIDC code flow; <c>OnTokenValidated</c> creates the session when Keycloak redirects back.</summary>
    public Task<IResult> LoginAsync(HttpContext httpContext)
    {
        var values = httpContext.Request.Query["returnUrl"];
        var returnUrl = values.Count == 1 ? values[0] : null;
        var properties = new AuthenticationProperties
        {
            RedirectUri = LoginRedirectPolicy.IsAllowed(returnUrl, options.Value.AllowedRedirectUrls) ? returnUrl : Home
        };

        foreach (var name in options.Value.AllowedOidcParameters ?? [])
        {
            var parameter = httpContext.Request.Query[name];
            if (parameter.Count == 1 && !string.IsNullOrWhiteSpace(parameter[0]))
                properties.SetParameter(name, parameter[0]);
        }

        return Task.FromResult<IResult>(TypedResults.Challenge(properties));
    }
}
