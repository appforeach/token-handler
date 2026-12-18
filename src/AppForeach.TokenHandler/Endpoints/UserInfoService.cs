using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Models;
using Microsoft.AspNetCore.Http;

namespace AppForeach.TokenHandler.Services;

/// <summary>Returns user information for the authenticated token handler session.</summary>
public interface IUserInfoService
{
    Task<IResult> GetUserInfoAsync(HttpContext httpContext);
}

public class UserInfoService : IUserInfoService
{
    public Task<IResult> GetUserInfoAsync(HttpContext httpContext)
    {
        var identity = httpContext.User.Identities.FirstOrDefault(identity =>
            identity.IsAuthenticated && identity.AuthenticationType == TokenHandlerSessionDefaults.AuthenticationScheme);
        if (identity is null)
        {
            return Task.FromResult<IResult>(TypedResults.Unauthorized());
        }

        var emailVerified = bool.TryParse(identity.FindFirst("email_verified")?.Value, out var verified)
            ? (bool?)verified
            : null;
        var response = new UserInfoResponse(
            identity.FindFirst("sub")?.Value,
            identity.FindFirst("preferred_username")?.Value,
            identity.FindFirst("name")?.Value,
            identity.FindFirst("given_name")?.Value,
            identity.FindFirst("family_name")?.Value,
            identity.FindFirst("email")?.Value,
            emailVerified,
            identity.FindAll(identity.RoleClaimType).Select(claim => claim.Value).Distinct().ToArray());

        httpContext.Response.Headers.CacheControl = "no-store";
        return Task.FromResult<IResult>(TypedResults.Ok(response));
    }
}

