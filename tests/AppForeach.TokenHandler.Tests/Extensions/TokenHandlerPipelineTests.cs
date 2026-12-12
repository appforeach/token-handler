using System.Net;
using AppForeach.TokenHandler.Extensions;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace AppForeach.TokenHandler.Tests.Extensions;

/// <summary>
/// Requests through a host shaped like Poc.Yarp (explicit UseRouting, then UseTokenHandler and MapTokenHandlerEndpoints),
/// to check that the endpoints' authorization metadata is actually enforced.
/// </summary>
public class TokenHandlerPipelineTests
{
    private const string IdpAuthorizationEndpoint = "https://idp.test/auth";

    // A policy that challenges with the cookie scheme rather than the IdP, which tells "blocked by authorization"
    // (401, or a redirect to the cookie LoginPath /Account/Login/) apart from "login started" (redirect to the IdP).
    private static readonly AuthorizationPolicy SignedInWithCookie =
        new AuthorizationPolicyBuilder("Cookies").RequireAuthenticatedUser().Build();

    [Fact]
    public async Task PolicyOnTheGroup_IsEnforcedOnUserInfo()
    {
        await using var host = await StartHostAsync(
            authorization: options => options.AddPolicy("bff-user", SignedInWithCookie),
            group: group => group.RequireAuthorization("bff-user"));

        var response = await host.Client.GetAsync("/TokenHandler/userinfo");

        // The cookie scheme answers API endpoints such as userinfo with 401 instead of a login redirect.
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task PolicyOnTheGroup_LeavesLoginAnonymous()
    {
        await using var host = await StartHostAsync(
            authorization: options => options.AddPolicy("bff-user", SignedInWithCookie),
            group: group => group.RequireAuthorization("bff-user"));

        var response = await host.Client.GetAsync("/TokenHandler/authorize");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(IdpAuthorizationEndpoint, response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task FallbackPolicy_DoesNotBlockLogin()
    {
        await using var host = await StartHostAsync(authorization: options => options.FallbackPolicy = SignedInWithCookie);

        var response = await host.Client.GetAsync("/TokenHandler/authorize");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(IdpAuthorizationEndpoint, response.Headers.Location?.ToString());
    }

    // Why the docs tell hosts that call UseRouting themselves to call UseAuthorization after it: WebApplication's
    // automatically added UseAuthorization then runs before routing and can't see any endpoint's metadata.
    [Fact]
    public async Task WithoutUseAuthorizationAfterUseRouting_PolicyOnTheGroupFails()
    {
        await using var host = await StartHostAsync(
            authorization: options => options.AddPolicy("bff-user", SignedInWithCookie),
            group: group => group.RequireAuthorization("bff-user"),
            useAuthorizationAfterRouting: false);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => host.Client.GetAsync("/TokenHandler/userinfo"));

        Assert.Contains("authorization", exception.Message);
    }

    [Fact]
    public async Task WithoutUseAuthorizationAfterUseRouting_FallbackPolicyBlocksLogin()
    {
        await using var host = await StartHostAsync(
            authorization: options => options.FallbackPolicy = SignedInWithCookie,
            useAuthorizationAfterRouting: false);

        var response = await host.Client.GetAsync("/TokenHandler/authorize");

        // The fallback policy is applied before routing has found the endpoint and its AllowAnonymous.
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Account/Login", response.Headers.Location?.ToString());
    }

    private static async Task<TestHost> StartHostAsync(
        Action<AuthorizationOptions>? authorization = null,
        Action<RouteGroupBuilder>? group = null,
        bool useAuthorizationAfterRouting = true)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();

        builder.Services.AddTokenHandler(options =>
        {
            options.Authority = "https://idp.test/realms/poc";
            options.ClientId = "bff";
            options.ClientSecret = "secret";
        });

        // Static IdP metadata, so the OIDC handler never calls the authority.
        builder.Services.Configure<OpenIdConnectOptions>("oidc", options => options.Configuration = new OpenIdConnectConfiguration
        {
            AuthorizationEndpoint = IdpAuthorizationEndpoint,
            EndSessionEndpoint = "https://idp.test/logout"
        });

        if (authorization is not null)
        {
            builder.Services.AddAuthorization(authorization);
        }

        var app = builder.Build();

        app.UseRouting();
        if (useAuthorizationAfterRouting)
        {
            app.UseAuthorization();
        }
        app.UseTokenHandler();

        var routeGroup = app.MapTokenHandlerEndpoints();
        group?.Invoke(routeGroup);

        await app.StartAsync();
        return new TestHost(app, app.GetTestClient());
    }

    private sealed record TestHost(WebApplication App, HttpClient Client) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }
    }
}
