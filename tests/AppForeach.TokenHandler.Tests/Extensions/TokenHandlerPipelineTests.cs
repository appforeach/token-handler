using AppForeach.TokenHandler.Options;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Moq;

namespace AppForeach.TokenHandler.Tests.Extensions;

/// <summary>
/// Requests through a host shaped like Poc.Yarp (explicit UseRouting, UseAuthorization, UseTokenHandler, which also
/// maps the token handler endpoints, then a catch-all route standing in for YARP), with in-memory token storage and
/// static identity provider metadata.
/// </summary>
public class TokenHandlerPipelineTests
{
    private const string IdpAuthorizationEndpoint = "https://idp.test/auth";
    private const string IdpEndSessionEndpoint = "https://idp.test/logout";
    private const string IdpTokenEndpoint = "https://idp.test/realms/poc/protocol/openid-connect/token";
    private const string IdpRevocationEndpoint = "https://idp.test/realms/poc/protocol/openid-connect/revoke";
    private const string Proxied = "proxied";
    private const string SessionCookie = "session-id=session-1";
    private const string WhoAmIPath = "/test/whoami";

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

    // The session's user carries the claims of its stored ID token, with the oidc scheme's name and role claim types.
    [Theory]
    [InlineData("session-id=admin-session", "bob", true)]
    [InlineData(SessionCookie, "alice", false)]
    public async Task SessionScheme_UsesTheNameAndRolesFromTheSessionsIdToken(string cookie, string expectedName, bool expectedAdmin)
    {
        await using var host = await StartHostAsync();

        var response = await host.Client.SendAsync(Get(WhoAmIPath, ("Cookie", cookie)));

        Assert.Equal($"{expectedName}|{expectedAdmin}", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task UserInfo_WithUnreadableIdToken_StillAuthenticatesTheSession()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client.SendAsync(Get("/TokenHandler/userinfo", ("Cookie", "session-id=unreadable-id-token")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task CustomRoutes_ServeLoginAndLeaveTheDefaultRouteToTheCatchAll()
    {
        await using var host = await StartHostAsync(configure: options =>
        {
            options.EndpointOptions.RoutePrefix = "/bff";
            options.EndpointOptions.AuthorizePath = "login";
        });

        var login = await host.Client.GetAsync("/bff/login");
        // With a session, as the catch-all route (the proxy) needs one.
        var defaultRoute = await host.Client.SendAsync(Get("/TokenHandler/authorize", ("Cookie", SessionCookie)));

        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.StartsWith(IdpAuthorizationEndpoint, login.Headers.Location?.ToString());
        Assert.Equal(Proxied, await defaultRoute.Content.ReadAsStringAsync());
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

        var response = await host.Client.SendAsync(Post("/TokenHandler/logout", ("Cookie", SessionCookie)));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(IdpEndSessionEndpoint, response.Headers.Location?.ToString());
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), cookie => cookie.StartsWith("session-id=;"));
        Assert.False(host.Storage.Sessions.ContainsKey("session-1"));
    }

    [Fact]
    public async Task Logout_SendsTheStoredIdTokenAsIdTokenHint()
    {
        await using var host = await StartHostAsync();
        var storedIdToken = host.Storage.Sessions["session-1"].IdToken;

        var response = await host.Client.SendAsync(Post("/TokenHandler/logout", ("Cookie", SessionCookie)));

        var query = System.Web.HttpUtility.ParseQueryString(response.Headers.Location!.Query);
        Assert.Equal(storedIdToken, query["id_token_hint"]);
    }

    [Fact]
    public async Task Logout_RevokesTheSessionsRefreshTokenAtTheIdentityProvider()
    {
        await using var host = await StartHostAsync();

        await host.Client.SendAsync(Post("/TokenHandler/logout", ("Cookie", SessionCookie)));

        var revocation = Assert.Single(host.Idp.Requests, request => request.Uri == IdpRevocationEndpoint);
        Assert.Equal("refresh-token-1", revocation.Form["token"]);
        Assert.Equal("refresh_token", revocation.Form["token_type_hint"]);
        Assert.Equal("bff", revocation.Form["client_id"]);
    }

    [Fact]
    public async Task Logout_WhenRevocationFails_StillEndsTheSession()
    {
        await using var host = await StartHostAsync();
        host.Idp.RevocationStatus = HttpStatusCode.ServiceUnavailable;

        var response = await host.Client.SendAsync(Post("/TokenHandler/logout", ("Cookie", SessionCookie)));

        Assert.StartsWith(IdpEndSessionEndpoint, response.Headers.Location?.ToString());
        Assert.False(host.Storage.Sessions.ContainsKey("session-1"));
    }

    [Fact]
    public async Task Logout_WithoutSession_RedirectsToTheConfiguredUrl_WhateverTheRequestAsksFor()
    {
        await using var host = await StartHostAsync(configure: options => options.PostLogoutRedirectUri = "https://localhost:3000/");
        var request = new HttpRequestMessage(HttpMethod.Post, "/TokenHandler/logout?returnUrl=https://evil.test/")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["returnUrl"] = "https://evil.test/",
                ["redirect_uri"] = "https://evil.test/"
            })
        };

        var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("https://localhost:3000/", response.Headers.Location?.ToString());
        Assert.Empty(host.Idp.Requests);
    }

    [Fact]
    public async Task Login_PutsNoTokenInAnyCookie_AndStoresTheTokensForTheSession()
    {
        await using var host = await StartHostAsync();

        // Start the code flow: the BFF redirects to the IdP and sets its correlation and nonce cookies.
        var challenge = await host.Client.GetAsync("/TokenHandler/authorize");
        var authorizeQuery = System.Web.HttpUtility.ParseQueryString(challenge.Headers.Location!.Query);
        host.Idp.Nonce = authorizeQuery["nonce"];

        // The IdP posts the code back (form_post); the BFF redeems it at the stub token endpoint.
        var callback = new HttpRequestMessage(HttpMethod.Post, "/signin-oidc")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["code"] = "auth-code",
                ["state"] = authorizeQuery["state"]!
            })
        };
        callback.Headers.TryAddWithoutValidation("Cookie", CookieHeader(challenge));
        var response = await host.Client.SendAsync(callback);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var setCookies = response.Headers.GetValues("Set-Cookie").ToList();
        var sessionId = CookieValue(setCookies, "session-id");
        Assert.NotNull(sessionId);
        var stored = host.Storage.Sessions[sessionId];
        Assert.Equal(StubIdentityProvider.AccessToken, stored.AccessToken);
        Assert.Equal(StubIdentityProvider.RefreshToken, stored.RefreshToken);

        Assert.DoesNotContain(setCookies, cookie =>
            cookie.Contains(StubIdentityProvider.AccessToken) || cookie.Contains(StubIdentityProvider.RefreshToken));
        var authCookie = CookieValue(setCookies, ".AspNetCore.Cookies");
        Assert.NotNull(authCookie);
        var ticket = host.App.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get("Cookies").TicketDataFormat.Unprotect(authCookie);
        Assert.NotNull(ticket);
        Assert.Empty(ticket.Properties.GetTokens());
    }

    [Fact]
    public async Task Logout_WithBearerAccessTokenAndNoCookie_LeavesSessionInStorage()
    {
        await using var host = await StartHostAsync();

        await host.Client.SendAsync(Post("/TokenHandler/logout", ("Authorization", JwtBearerDefaults.AuthenticationScheme + " access-token")));

        Assert.True(host.Storage.Sessions.ContainsKey("session-1"));
    }

    [Fact]
    public async Task Logout_WhenTheIdentityProviderHasNoEndSessionEndpoint_StillLogsOutLocally()
    {
        await using var host = await StartHostAsync(
            endSessionEndpoint: null,
            configure: options => options.PostLogoutRedirectUri = "https://localhost:3000/");

        var response = await host.Client.SendAsync(Post("/TokenHandler/logout", ("Cookie", SessionCookie)));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("https://localhost:3000/", response.Headers.Location?.ToString());
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), cookie => cookie.StartsWith("session-id=;"));
        Assert.False(host.Storage.Sessions.ContainsKey("session-1"));
    }

    [Theory]
    [InlineData("POST", "/TokenHandler/authorize", "GET")]
    [InlineData("HEAD", "/TokenHandler/authorize", "GET")]
    [InlineData("GET", "/TokenHandler/logout", "POST")]
    [InlineData("PUT", "/TokenHandler/logout", "POST")]
    [InlineData("DELETE", "/TokenHandler/logout", "POST")]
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
        Action<TokenHandlerOptions>? configure = null,
        bool useAuthorizationAfterRouting = true,
        string? endSessionEndpoint = IdpEndSessionEndpoint,
        string authenticationCookieName = "session-id")
    {
        // Production pins the behavior: in Development WebApplication would add the developer exception page.
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseTestServer();

        // Registered before AddTokenHandler, whose TryAdd registrations then keep these.
        var storage = new InMemoryTokenStorage();
        storage.Sessions["session-1"] = new OpenIdConnectMessage { AccessToken = "access-token-1", RefreshToken = "refresh-token-1", IdToken = IdToken("alice", "user") };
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
            configure?.Invoke(options);
        });

        // Static IdP metadata, so the OIDC handler never fetches discovery; the token and revocation endpoints are
        // answered by the stub, through the OIDC backchannel and the token handler's own HttpClient.
        var idp = new StubIdentityProvider();
        builder.Services.Configure<OpenIdConnectOptions>("oidc", options =>
        {
            var configuration = new OpenIdConnectConfiguration
            {
                Issuer = StubIdentityProvider.Issuer,
                AuthorizationEndpoint = IdpAuthorizationEndpoint,
                TokenEndpoint = IdpTokenEndpoint,
                EndSessionEndpoint = endSessionEndpoint
            };
            configuration.SigningKeys.Add(StubIdentityProvider.SigningKey);
            options.Configuration = configuration;
            options.BackchannelHttpHandler = idp;
        });
        builder.Services.AddHttpClient(ConfigurationExtensions.TokenHandlerHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => idp);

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

        // Test-only route that shows the user the token handler session scheme authenticates.
        app.MapGet(WhoAmIPath, async (HttpContext context) =>
        {
            var result = await context.AuthenticateAsync(TokenHandlerSessionDefaults.AuthenticationScheme);
            return $"{result.Principal?.Identity?.Name}|{result.Principal?.IsInRole("admin") ?? false}";
        }).AllowAnonymous();

        // Stands in for YARP's "/{**catch-all}" route.
        app.Map("/{**catch-all}", () => Proxied);

        await app.StartAsync();
        return new TestHost(app, app.GetTestClient(), storage, idp);
    }

    private static HttpRequestMessage Post(string path, (string Name, string Value) header)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.TryAddWithoutValidation(header.Name, header.Value);
        return request;
    }

    // The name=value pairs of a response's Set-Cookie headers, as a request's Cookie header.
    private static string CookieHeader(HttpResponseMessage response) =>
        string.Join("; ", response.Headers.GetValues("Set-Cookie").Select(cookie => cookie.Split(';')[0]));

    private static string? CookieValue(IEnumerable<string> setCookies, string name) =>
        setCookies.Select(cookie => cookie.Split(';')[0])
            .Where(pair => pair.StartsWith(name + "=", StringComparison.Ordinal))
            .Select(pair => pair[(name.Length + 1)..])
            .FirstOrDefault(value => value.Length > 0);

    /// <summary>The token and revocation endpoints of the test identity provider; records what the BFF sends.</summary>
    private sealed class StubIdentityProvider : HttpMessageHandler
    {
        public const string Issuer = "https://idp.test/realms/poc";
        public const string AccessToken = "issued-access-token";
        public const string RefreshToken = "issued-refresh-token";

        public static readonly RsaSecurityKey SigningKey = new(System.Security.Cryptography.RSA.Create(2048)) { KeyId = "test-key" };

        public ConcurrentQueue<(string Uri, System.Collections.Specialized.NameValueCollection Form)> Requests { get; } = new();
        public HttpStatusCode RevocationStatus { get; set; } = HttpStatusCode.OK;
        public string? Nonce { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!.GetLeftPart(UriPartial.Path);
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Enqueue((uri, System.Web.HttpUtility.ParseQueryString(body)));

            return uri switch
            {
                IdpRevocationEndpoint => new HttpResponseMessage(RevocationStatus),
                IdpTokenEndpoint => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
                        {
                            ["access_token"] = AccessToken,
                            ["refresh_token"] = RefreshToken,
                            ["id_token"] = CreateIdToken(),
                            ["token_type"] = "Bearer",
                            ["expires_in"] = 300
                        }),
                        System.Text.Encoding.UTF8,
                        "application/json")
                },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        }

        private string CreateIdToken() =>
            new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = Issuer,
                Audience = "bff",
                Expires = DateTime.UtcNow.AddMinutes(5),
                Claims = new Dictionary<string, object>
                {
                    ["sub"] = "carol-id",
                    ["preferred_username"] = "carol",
                    ["nonce"] = Nonce ?? string.Empty
                },
                SigningCredentials = new SigningCredentials(SigningKey, SecurityAlgorithms.RsaSha256)
            });
    }

    private sealed record TestHost(WebApplication App, HttpClient Client, InMemoryTokenStorage Storage, StubIdentityProvider Idp) : IAsyncDisposable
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
