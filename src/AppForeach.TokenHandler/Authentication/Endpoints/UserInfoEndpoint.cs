using AppForeach.TokenHandler.Logging;
using Microsoft.Extensions.Logging;
using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Sessions.Extensions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.Json.Serialization;

namespace AppForeach.TokenHandler.Authentication.Endpoints;

/// <summary>Returns user information for the authenticated token handler session.</summary>
public interface IUserInfoEndpoint
{
    Task<IResult> GetUserInfoAsync(HttpContext httpContext);
}

public class UserInfoEndpoint(ITokenStorageService tokenStorage, IOptionsMonitor<OpenIdConnectOptions> oidcOptions, ILogger<UserInfoEndpoint> logger) : IUserInfoEndpoint
{
    private static readonly JwtSecurityTokenHandler JwtReader = new();

    public async Task<IResult> GetUserInfoAsync(HttpContext httpContext)
    {
        var authentication = await httpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        var sessionId = authentication.GetSessionId();
        var user = authentication.Principal ?? httpContext.User;
        if (sessionId is null)
        {
            logger.LogInformation(TokenHandlerEventIds.RequestUnauthorized, "Unauthorized request for {Name} {Surname} (sub: {Sub}).", user.GetGivenName() ?? "unknown", user.GetSurname() ?? "unknown", user.GetUserSubject()?.Value ?? "unknown");
            return TypedResults.Unauthorized();
        }

        var tokens = await tokenStorage.GetAsync(sessionId, httpContext.RequestAborted);
        if (tokens is null)
        {
            logger.LogInformation(TokenHandlerEventIds.RequestUnauthorized, "Unauthorized request for {Name} {Surname} (sub: {Sub}).", user.GetGivenName() ?? "unknown", user.GetSurname() ?? "unknown", user.GetUserSubject()?.Value ?? "unknown");
            return TypedResults.Unauthorized();
        }

        var claims = ReadIdTokenClaims(tokens.IdToken);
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

    private Claim[] ReadIdTokenClaims(string? idToken)
    {
        if (string.IsNullOrEmpty(idToken))
        {
            return [];
        }

        try
        {
            return JwtReader.ReadJwtToken(idToken).Claims.ToArray();
        }
        catch (Exception ex) when (ex is ArgumentException or SecurityTokenException)
        {
            logger.LogError(TokenHandlerEventIds.UserInfoFailed, ex, "Failed to read the ID token.");
            return [];
        }
    }
}

/// <summary>Profile information from the authenticated token handler session.</summary>
public sealed record UserInfoResponse(
    [property: JsonPropertyName("sub")] string? Subject,
    [property: JsonPropertyName("preferred_username")] string? PreferredUsername,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("given_name")] string? GivenName,
    [property: JsonPropertyName("family_name")] string? FamilyName,
    [property: JsonPropertyName("email")] string? Email,
    [property: JsonPropertyName("email_verified")] bool? EmailVerified,
    [property: JsonPropertyName("roles")] string[] Roles);
