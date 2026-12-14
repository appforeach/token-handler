using AppForeach.TokenHandler.Options;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Moq;

namespace AppForeach.TokenHandler.Tests.Extensions;

/// <summary>
/// Requests through a host shaped like Poc.Yarp (explicit UseRouting, UseAuthorization, UseTokenHandler,
/// MapTokenHandlerEndpoints, then a catch-all route standing in for YARP), with in-memory token storage and static
/// identity provider metadata.
/// </summary>
public class TokenHandlerPipelineTests
{
    private const string IdpAuthorizationEndpoint = "https://idp.test/auth";
    private const string IdpEndSessionEndpoint = "https://idp.test/logout";
    private const string Proxied = "proxied";
    private const string SessionCookie = "session-id=session-1";

    // A policy that challenges with the cookie scheme rather than the IdP, which tells "blocked by authorization"
    // (401, or a redirect to the cookie LoginPath /Account/Login/) apart from "login started" (redirect to the IdP).
    private static readonly AuthorizationPolicy SignedInWithCookie =
        new AuthorizationPolicyBuilder("Cookies").RequireAuthenticatedUser().Build();

    [Fact]
    public async Task UserInfo_WithoutSession_Returns401()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client.GetAsync("/TokenHandler/userinfo");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task UserInfo_WithSessionCookie_ReturnsThePlaceholderAsText()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client.SendAsync(Get("/TokenHandler/userinfo", ("Cookie", SessionCookie)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("TBD", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task UserInfo_WithBearerAccessTokenButNoCookie_Returns401()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client.SendAsync(Get(
            "/TokenHandler/userinfo",
            ("Authorization", JwtBearerDefaults.AuthenticationScheme + " access-token")));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task UserInfo_WithSessionCookieAndBearerHeader_AuthenticatesCookieSession()
    {
        await using var host = await StartHostAsync();

        var request = new HttpRequestMessage(HttpMethod.Get, "/TokenHandler/userinfo");
        request.Headers.TryAddWithoutValidation("Cookie", SessionCookie);
        request.Headers.TryAddWithoutValidation("Authorization", JwtBearerDefaults.AuthenticationScheme + " caller-access-token");

        var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task UserInfo_WithConfiguredSessionCookieName_AuthenticatesTheSession()
    {
        await using var host = await StartHostAsync(authenticationCookieName: "custom-session");

        var response = await host.Client.SendAsync(Get("/TokenHandler/userinfo", ("Cookie", "custom-session=session-1")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("TBD", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task UserInfo_UnderCookieFallbackPolicy_AcceptsTheSession()
    {
        await using var host = await StartHostAsync(authorization: options => options.FallbackPolicy = SignedInWithCookie);

        var withSession = await host.Client.SendAsync(Get("/TokenHandler/userinfo", ("Cookie", SessionCookie)));
        var withoutSession = await host.Client.GetAsync("/TokenHandler/userinfo");

        // userinfo's own policy replaces the fallback, so no ASP.NET auth cookie is needed, and there is no redirect.
        Assert.Equal(HttpStatusCode.OK, withSession.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, withoutSession.StatusCode);
    }

    [Fact]
    public async Task PolicyOnTheGroup_IsEnforcedOnUserInfo()
    {
        await using var host = await StartHostAsync(
            authorization: options => options.AddPolicy("nobody", policy => policy.RequireAssertion(_ => false)),
            group: group => group.RequireAuthorization("nobody"));

        // A session alone isn't enough: the host policy's requirements are checked for the session's user too.
        var response = await host.Client.SendAsync(Get("/TokenHandler/userinfo", ("Cookie", SessionCookie)));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("session-id=admin-session", HttpStatusCode.OK)]
    [InlineData(SessionCookie, HttpStatusCode.Forbidden)]
    public async Task RolePolicyOnTheGroup_UsesTheRolesFromTheSessionsIdToken(string cookie, HttpStatusCode expected)
    {
        // A host policy that names no scheme: ASP.NET evaluates it against the session's user, which must carry the
        // user's claims for this to work for anyone.
        await using var host = await StartHostAsync(
            authorization: options => options.AddPolicy("admins", policy => policy.RequireRole("admin")),
            group: group => group.RequireAuthorization("admins"));

        var response = await host.Client.SendAsync(Get("/TokenHandler/userinfo", ("Cookie", cookie)));

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task NamePolicyOnTheGroup_UsesTheNameClaimOfTheOidcScheme()
    {
        await using var host = await StartHostAsync(
            authorization: options => options.AddPolicy("alice", policy => policy.RequireAssertion(context => context.User.Identity?.Name == "alice")),
            group: group => group.RequireAuthorization("alice"));

        var response = await host.Client.SendAsync(Get("/TokenHandler/userinfo", ("Cookie", SessionCookie)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task UserInfo_WithUnreadableIdToken_StillAuthenticatesTheSession()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client.SendAsync(Get("/TokenHandler/userinfo", ("Cookie", "session-id=unreadable-id-token")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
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

    [Fact]
    public async Task Logout_RemovesTheSessionAndRedirectsToTheEndSessionEndpoint()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client.SendAsync(Get("/TokenHandler/logout", ("Cookie", SessionCookie)));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(IdpEndSessionEndpoint, response.Headers.Location?.ToString());
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), cookie => cookie.StartsWith("session-id=;"));
        Assert.False(host.Storage.Sessions.ContainsKey("session-1"));
    }

    [Fact]
    public async Task Logout_WithBearerAccessTokenAndNoCookie_LeavesSessionInStorage()
    {
        await using var host = await StartHostAsync();

        await host.Client.SendAsync(Get("/TokenHandler/logout", ("Authorization", JwtBearerDefaults.AuthenticationScheme + " access-token")));

        Assert.True(host.Storage.Sessions.ContainsKey("session-1"));
    }

    [Fact]
    public async Task Logout_WhenTheIdentityProviderHasNoEndSessionEndpoint_StillLogsOutLocally()
    {
        await using var host = await StartHostAsync(endSessionEndpoint: null);

        var response = await host.Client.SendAsync(Get("/TokenHandler/logout", ("Cookie", SessionCookie)));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", response.Headers.Location?.ToString());
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), cookie => cookie.StartsWith("session-id=;"));
        Assert.False(host.Storage.Sessions.ContainsKey("session-1"));
    }

    [Theory]
    [InlineData("POST", "/TokenHandler/authorize", "GET")]
    [InlineData("HEAD", "/TokenHandler/authorize", "GET")]
    [InlineData("PUT", "/TokenHandler/logout", "GET, POST")]
    [InlineData("DELETE", "/TokenHandler/logout", "GET, POST")]
    [InlineData("POST", "/TokenHandler/userinfo", "GET")]
    public async Task OtherMethods_Get405_InsteadOfReachingTheCatchAllRoute(string method, string path, string allow)
    {
        await using var host = await StartHostAsync();

        var response = await host.Client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Equal(allow, string.Join(", ", response.Content.Headers.Allow));
    }

    [Fact]
    public async Task OtherPaths_StillReachTheCatchAllRoute()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client.SendAsync(Get("/TokenHandler/something-else", ("Cookie", SessionCookie)));

        Assert.Equal(Proxied, await response.Content.ReadAsStringAsync());
    }

    // Why the docs tell hosts that call UseRouting themselves to call UseAuthorization after it: WebApplication's
    // automatically added UseAuthorization then runs before routing and can't see any endpoint's metadata.
    [Fact]
    public async Task WithoutUseAuthorizationAfterUseRouting_UserInfoFails()
    {
        await using var host = await StartHostAsync(useAuthorizationAfterRouting: false);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.Client.SendAsync(Get("/TokenHandler/userinfo", ("Cookie", SessionCookie))));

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

    // An unsigned ID token as stored after login, with the name and role claims the oidc scheme is configured for.
    private static string IdToken(string userName, string role) =>
        new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: "https://idp.test/realms/poc",
            claims: [new Claim("sub", $"{userName}-id"), new Claim("preferred_username", userName), new Claim("roles", role)]));

    private static HttpRequestMessage Get(string path, (string Name, string Value) header)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation(header.Name, header.Value);
        return request;
    }

    private static async Task<TestHost> StartHostAsync(
        Action<AuthorizationOptions>? authorization = null,
        Action<RouteGroupBuilder>? group = null,
        bool useAuthorizationAfterRouting = true,
        string? endSessionEndpoint = IdpEndSessionEndpoint,
        string authenticationCookieName = "session-id")
    {
        // Production pins the behavior: in Development WebApplication would add the developer exception page.
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseTestServer();

        // Registered before AddTokenHandler, whose TryAdd registrations then keep these.
        var storage = new InMemoryTokenStorage();
        storage.Sessions["session-1"] = new OpenIdConnectMessage { AccessToken = "access-token-1", IdToken = IdToken("alice", "user") };
        storage.Sessions["admin-session"] = new OpenIdConnectMessage { AccessToken = "access-token-2", IdToken = IdToken("bob", "admin") };
        storage.Sessions["unreadable-id-token"] = new OpenIdConnectMessage { AccessToken = "access-token-3", IdToken = "not-a-jwt" };
        builder.Services.AddSingleton<ITokenStorageService>(storage);
        builder.Services.AddSingleton(Mock.Of<ITokenRefreshService>());

        builder.Services.AddTokenHandler(options =>
        {
            options.CacheOptions.RedisConnectionString = "redis.example:6379";
            options.AuthenticationCookieName = authenticationCookieName;
            options.ConfigureOidcOptions = oidcOptions =>
            {
                oidcOptions.Authority = "https://idp.test/realms/poc";
                oidcOptions.ClientId = "bff";
                oidcOptions.ClientSecret = "secret";
            };
        });

        // Static IdP metadata, so the OIDC handler never calls the authority.
        builder.Services.Configure<OpenIdConnectOptions>("oidc", options => options.Configuration = new OpenIdConnectConfiguration
        {
            AuthorizationEndpoint = IdpAuthorizationEndpoint,
            EndSessionEndpoint = endSessionEndpoint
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

        // Stands in for YARP's "/{**catch-all}" route.
        app.Map("/{**catch-all}", () => Proxied);

        await app.StartAsync();
        return new TestHost(app, app.GetTestClient(), storage);
    }

    private sealed record TestHost(WebApplication App, HttpClient Client, InMemoryTokenStorage Storage) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }
    }

    private sealed class InMemoryTokenStorage : ITokenStorageService
    {
        public ConcurrentDictionary<string, OpenIdConnectMessage> Sessions { get; } = new();

        public Task StoreAsync(string sessionId, OpenIdConnectMessage tokenResponse, CancellationToken cancellationToken = default)
        {
            Sessions[sessionId] = tokenResponse;
            return Task.CompletedTask;
        }

        public ValueTask<OpenIdConnectMessage?> GetAsync(string sessionId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Sessions.TryGetValue(sessionId, out var tokens) ? tokens : null);

        public Task<IReadOnlyCollection<string>> GetSessionIdsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyCollection<string>>(Sessions.Keys.ToList());

        public Task RemoveAsync(string sessionId, CancellationToken cancellationToken = default)
        {
            Sessions.TryRemove(sessionId, out _);
            return Task.CompletedTask;
        }
    }
}
