using System.Security.Claims;
using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Models;
using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AppForeach.TokenHandler.Tests.Services;

public class UserInfoServiceTests
{
    [Fact]
    public async Task GetUserInfoAsync_ReturnsProfileAndConfiguredRoles()
    {
        var context = CreateContext(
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
                new(TokenHandlerSessionDefaults.SessionIdClaimType, "session-123")
            ], "custom_roles");

        var result = Assert.IsType<Ok<UserInfoResponse>>(await new UserInfoService().GetUserInfoAsync(context));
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

        var context = CreateContext(claims, "roles");
        var result = Assert.IsType<Ok<UserInfoResponse>>(await new UserInfoService().GetUserInfoAsync(context));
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

    [Fact]
    public async Task GetUserInfoAsync_WithOtherAuthenticationScheme_ReturnsUnauthorized()
    {
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "other-user")], "other"))
        };

        Assert.IsType<UnauthorizedHttpResult>(await new UserInfoService().GetUserInfoAsync(context));
    }

    private static DefaultHttpContext CreateContext(IEnumerable<Claim> claims, string roleClaimType) => new()
    {
        User = new ClaimsPrincipal(new ClaimsIdentity(
            claims, TokenHandlerSessionDefaults.AuthenticationScheme, "preferred_username", roleClaimType))
    };
}
