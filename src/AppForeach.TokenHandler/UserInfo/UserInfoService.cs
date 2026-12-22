using AppForeach.TokenHandler.Common;
using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Sessions.Extensions;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.AspNetCore.Http;

namespace AppForeach.TokenHandler.UserInfo;

/// <summary>Returns user information for the authenticated token handler session.</summary>
public interface IUserInfoService
{
    Task<IResult> GetUserInfoAsync(HttpContext httpContext);
}

public class UserInfoService(ITokenStorageService tokenStorage, IOptionsMonitor<OpenIdConnectOptions> oidcOptions, ILogger<UserInfoService> logger) : IUserInfoService
{
    private static readonly JwtSecurityTokenHandler JwtReader = new();

    public async Task<IResult> GetUserInfoAsync(HttpContext httpContext)
    {
        var authentication = await httpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        var sessionId = authentication.GetSessionId();
        if (sessionId is null)
        {
            return TypedResults.Unauthorized();
        }

        var tokens = await tokenStorage.GetAsync(sessionId, httpContext.RequestAborted);
        if (tokens is null)
        {
            return TypedResults.Unauthorized();
        }

        var claims = ReadIdTokenClaims(tokens.IdToken, sessionId);
        string? FindClaim(string type) => claims.FirstOrDefault(claim => claim.Type == type)?.Value;
        var roleClaimType = oidcOptions.Get(TokenHandlerDefaults.OidcScheme).TokenValidationParameters.RoleClaimType;
        var emailVerified = bool.TryParse(FindClaim("email_verified"), out var verified)
            ? (bool?)verified
            : null;
        var response = new UserInfoResponse(
            FindClaim("sub"),
            FindClaim("preferred_username"),
            FindClaim("name"),
            FindClaim("given_name"),
            FindClaim("family_name"),
            FindClaim("email"),
            emailVerified,
            claims.Where(claim => claim.Type == roleClaimType).Select(claim => claim.Value).Distinct().ToArray());

        httpContext.Response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(response);
    }

    private Claim[] ReadIdTokenClaims(string? idToken, string sessionId)
    {
        if (string.IsNullOrEmpty(idToken))
        {
            return [];
        }

        try
        {
            return JwtReader.ReadJwtToken(idToken).Claims.ToArray();
        }
        catch (Exception exception) when (exception is ArgumentException or SecurityTokenException)
        {
            logger.LogWarning(exception, "The ID token stored for session {SessionId} can't be read; its claims are left out.", sessionId);
            return [];
        }
    }
}
