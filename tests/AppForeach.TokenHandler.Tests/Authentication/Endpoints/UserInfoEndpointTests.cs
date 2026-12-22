using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Authentication.Endpoints;
using System.Security.Claims;
using System.IdentityModel.Tokens.Jwt;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Moq;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AppForeach.TokenHandler.Tests.Authentication.Endpoints;

public class UserInfoEndpointTests
{
    [Fact]
    public async Task GetUserInfoAsync_ReturnsProfileAndConfiguredRoles()
    {
        var (context, service) = CreateContext(
            [
                new("sub", "user-123"),
                new("preferred_username", "jdoe"),
                new("name", "John Doe"),
                new("given_name", "John"),
                new("family_name", "Doe"),
                new("email", "john@example.com"),
                new("email_verified", "true"),
                new("custom_roles", "admin"),
                new("custom_roles", "user"),
                new("custom_roles", "admin"),
                new("roles", "other"),
                new("unrelated", "value")
            ], "custom_roles");

        var result = Assert.IsType<Ok<UserInfoResponse>>(await service.GetUserInfoAsync(context));
        var profile = Assert.IsType<UserInfoResponse>(result.Value);

        Assert.Equal("user-123", profile.Subject);
        Assert.Equal("jdoe", profile.PreferredUsername);
        Assert.Equal("John Doe", profile.Name);
        Assert.Equal("John", profile.GivenName);
        Assert.Equal("Doe", profile.FamilyName);
        Assert.Equal("john@example.com", profile.Email);
        Assert.True(profile.EmailVerified);
        Assert.Equal(new[] { "admin", "user" }, profile.Roles);
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("false", false)]
    [InlineData("invalid", null)]
    public async Task GetUserInfoAsync_WithPartialClaims_ReturnsNullForMissingFields(string? emailVerified, bool? expected)
    {
        var claims = new List<Claim> { new("sub", "user-123") };
        if (emailVerified is not null)
        {
            claims.Add(new Claim("email_verified", emailVerified));
        }

        var (context, service) = CreateContext(claims, "roles");
        var result = Assert.IsType<Ok<UserInfoResponse>>(await service.GetUserInfoAsync(context));
        var profile = Assert.IsType<UserInfoResponse>(result.Value);

        Assert.Equal("user-123", profile.Subject);
        Assert.Null(profile.PreferredUsername);
        Assert.Null(profile.Name);
        Assert.Null(profile.GivenName);
        Assert.Null(profile.FamilyName);
        Assert.Null(profile.Email);
        Assert.Equal(expected, profile.EmailVerified);
        Assert.Empty(profile.Roles);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(true, "session-123")]
    public async Task GetUserInfoAsync_WithoutUsableSession_ReturnsUnauthorized(bool authenticated, string? sessionId)
    {
        var (context, service) = CreateContext([], "roles", authenticated, sessionId, hasTokens: false);
        Assert.IsType<UnauthorizedHttpResult>(await service.GetUserInfoAsync(context));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-jwt")]
    public async Task GetUserInfoAsync_WithoutReadableIdToken_ReturnsEmptyProfile(string? idToken)
    {
        var (context, service) = CreateContext([], "roles", idToken: idToken, useExplicitIdToken: true);
        var result = Assert.IsType<Ok<UserInfoResponse>>(await service.GetUserInfoAsync(context));
        Assert.Null(result.Value!.Subject);
        Assert.Empty(result.Value.Roles);
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
    }

    private static (DefaultHttpContext, UserInfoEndpoint) CreateContext(
        IEnumerable<Claim> claims, string roleClaimType, bool authenticated = true,
        string? sessionId = "session-123", bool hasTokens = true,
        string? idToken = null, bool useExplicitIdToken = false)
    {
        var context = new DefaultHttpContext { RequestAborted = new CancellationTokenSource().Token };
        var auth = new Mock<IAuthenticationService>();
        var identity = new ClaimsIdentity(sessionId is null ? [] : new[] { new Claim(AppForeach.TokenHandler.Sessions.Extensions.SessionExtensions.SessionIdClaimType, sessionId) }, "Cookies");
        auth.Setup(a => a.AuthenticateAsync(context, CookieAuthenticationDefaults.AuthenticationScheme))
            .ReturnsAsync(authenticated
                ? AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "Cookies"))
                : AuthenticateResult.NoResult());
        context.RequestServices = new ServiceCollection().AddSingleton(auth.Object).BuildServiceProvider();
        var storage = new Mock<ITokenStorageService>(MockBehavior.Strict);
        if (sessionId is not null)
        {
            var token = useExplicitIdToken ? idToken : new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(claims: claims));
            storage.Setup(s => s.GetAsync(sessionId, context.RequestAborted))
                .ReturnsAsync(hasTokens ? new OpenIdConnectMessage { IdToken = token } : null);
        }
        var options = new Mock<IOptionsMonitor<OpenIdConnectOptions>>();
        var oidc = new OpenIdConnectOptions();
        oidc.TokenValidationParameters.RoleClaimType = roleClaimType;
        options.Setup(o => o.Get("oidc")).Returns(oidc);
        return (context, new UserInfoEndpoint(storage.Object, options.Object, NullLogger<UserInfoEndpoint>.Instance));
    }
}
