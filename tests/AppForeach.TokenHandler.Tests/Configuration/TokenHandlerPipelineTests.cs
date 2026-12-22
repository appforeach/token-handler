using AppForeach.TokenHandler.Authentication;
using AppForeach.TokenHandler.Configuration.Extensions;
using AppForeach.TokenHandler.Configuration.Options;
using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Tests.Common;
using AppForeach.TokenHandler.Tokens;
using AppForeach.TokenHandler.UserInfo;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Text.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Moq;
using Medallion.Threading;
using StackExchange.Redis;
using SetCookieHeaderValue = Microsoft.Net.Http.Headers.SetCookieHeaderValue;

using static AppForeach.TokenHandler.Sessions.Extensions.SessionExtensions;

namespace AppForeach.TokenHandler.Tests.Configuration;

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
    private const string IdpParEndpoint = "https://idp.test/par";
    private const string IdpRevocationEndpoint = "https://idp.test/realms/poc/protocol/openid-connect/revoke";
    private const string Proxied = "proxied";
    private const string WhoAmIPath = "/test/whoami";

    // A policy that challenges with the cookie scheme rather than the IdP, which tells "blocked by authorization"
    // (401, or a redirect to the framework's default cookie login path) apart from "login started" (redirect to the IdP).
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
    public async Task UserInfo_WithInvalidCookie_Returns401()
    {
        await using var host = await StartHostAsync();
        var response = await host.Client.SendAsync(Get("/TokenHandler/userinfo", ("Cookie", "session-id=invalid")));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UserInfo_WithUnusableTokenSession_DoesNotInvokeProfile(bool refreshRequired)
    {
        var userInfo = new Mock<IUserInfoService>(MockBehavior.Strict);
        await using var host = await StartHostAsync(useRealTokenService: true, configureServices: services =>
            services.AddScoped<IUserInfoService>(_ => userInfo.Object));
        var cookie = await host.CreateSessionCookieAsync("session-1");
        if (refreshRequired)
        {
            host.Storage.Sessions["session-1"] = new OpenIdConnectMessage
            {
                AccessToken = ExpiringAccessToken()
            };
        }
        else
        {
            await host.Storage.RemoveAsync("session-1");
        }

        var response = await host.Client.SendAsync(Get("/TokenHandler/userinfo", ("Cookie", cookie)));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        userInfo.Verify(service => service.GetUserInfoAsync(It.IsAny<HttpContext>()), Times.Never);
    }

    [Fact]
    public async Task UserInfo_WithCookieTicketMissingSessionId_DoesNotInvokeProfile()
    {
        var userInfo = new Mock<IUserInfoService>(MockBehavior.Strict);
        await using var host = await StartHostAsync(configureServices: services =>
        {
            services.AddScoped<IUserInfoService>(_ => userInfo.Object);
            services.Configure<CookieAuthenticationOptions>("Cookies", options =>
                options.Events.OnValidatePrincipal = context =>
                {
                    context.ReplacePrincipal(new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim("sub", "user")], "Cookies")));
                    return Task.CompletedTask;
                });
        });
        var cookie = await host.CreateSessionCookieAsync("session-1");
        var response = await host.Client.SendAsync(Get("/TokenHandler/userinfo", ("Cookie", cookie)));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        userInfo.Verify(service => service.GetUserInfoAsync(It.IsAny<HttpContext>()), Times.Never);
    }

    private static string ExpiringAccessToken() =>
        new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(expires: DateTime.UtcNow.AddSeconds(10)));

    [Fact]
    public async Task UserInfo_AfterRequestTimeRefresh_ReturnsUpdatedProfile()
    {
        await using var host = await StartHostAsync(useRealTokenService: true);
        host.Storage.Sessions["session-1"].AccessToken = ExpiringAccessToken();
        var cookie = await host.CreateSessionCookieAsync("session-1");

        var response = await host.Client.SendAsync(Get("/TokenHandler/userinfo", ("Cookie", cookie)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var profile = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("carol", profile.RootElement.GetProperty("preferred_username").GetString());
        Assert.Equal("carol-id", profile.RootElement.GetProperty("sub").GetString());
        Assert.Empty(profile.RootElement.GetProperty("roles").EnumerateArray());
        Assert.Single(host.Idp.Requests, request => request.Uri == IdpTokenEndpoint);
    }

    [Fact]
    public async Task UserInfo_WithSessionCookie_ReturnsProfileAsJson()
    {
        await using var host = await StartHostAsync();

        var cookie = await host.CreateSessionCookieAsync("session-1");
        var response = await host.Client.SendAsync(Get("/TokenHandler/userinfo", ("Cookie", cookie)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var profile = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("alice", profile.RootElement.GetProperty("preferred_username").GetString());
        Assert.Equal("alice-id", profile.RootElement.GetProperty("sub").GetString());
        Assert.Equal("user", Assert.Single(profile.RootElement.GetProperty("roles").EnumerateArray()).GetString());
        Assert.Equal(JsonValueKind.Null, profile.RootElement.GetProperty("email_verified").ValueKind);
        Assert.Equal(8, profile.RootElement.EnumerateObject().Count());
    }

    [Fact]
    public async Task UserInfo_WithBearerAccessTokenButNoCookie_Returns401()
    {
        await using var host = await StartHostAsync(configureServices: services =>
        {
            services.AddAuthentication().AddJwtBearer(options =>
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = StubIdentityProvider.Issuer,
                    ValidAudience = "bff",
                    IssuerSigningKey = StubIdentityProvider.SigningKey
                };
            });
            services.PostConfigure<AuthenticationOptions>(options =>
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme);
        });
        var bearer = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: StubIdentityProvider.Issuer, audience: "bff",
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(StubIdentityProvider.SigningKey, SecurityAlgorithms.RsaSha256)));

        var response = await host.Client.SendAsync(Get(
            "/TokenHandler/userinfo", ("Authorization", "Bearer " + bearer)));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task UserInfo_WithSessionCookieAndBearerHeader_AuthenticatesCookieSession()
    {
        await using var host = await StartHostAsync();

        var request = new HttpRequestMessage(HttpMethod.Get, "/TokenHandler/userinfo");
        request.Headers.TryAddWithoutValidation("Cookie", await host.CreateSessionCookieAsync("session-1"));
        request.Headers.TryAddWithoutValidation("Authorization", JwtBearerDefaults.AuthenticationScheme + " caller-access-token");

        var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task UserInfo_WithConfiguredSessionCookieName_AuthenticatesTheSession()
    {
        await using var host = await StartHostAsync(authenticationCookieName: "custom-session");

        var cookie = await host.CreateSessionCookieAsync("session-1");
        var response = await host.Client.SendAsync(Get("/TokenHandler/userinfo", ("Cookie", cookie)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var profile = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("alice", profile.RootElement.GetProperty("preferred_username").GetString());
    }

    [Fact]
    public async Task UserInfo_UnderCookieFallbackPolicy_AcceptsTheSession()
    {
        await using var host = await StartHostAsync(authorization: options => options.FallbackPolicy = SignedInWithCookie);

        var withSession = await host.Client.SendAsync(Get("/TokenHandler/userinfo", ("Cookie", await host.CreateSessionCookieAsync("session-1"))));
        var withoutSession = await host.Client.GetAsync("/TokenHandler/userinfo");

        // userinfo's own policy replaces the fallback, so no ASP.NET auth cookie is needed, and there is no redirect.
        Assert.Equal(HttpStatusCode.OK, withSession.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, withoutSession.StatusCode);
    }

    // Host policies use the claims of the authenticated cookie ticket.
    [Theory]
    [InlineData("session-id=admin-session", "ticket-bob", false)]
    [InlineData("session-id=session-1", "ticket-alice", true)]
    public async Task CookiePolicy_UsesTicketNameAndRoles(string cookie, string expectedName, bool expectedAdmin)
    {
        await using var host = await StartHostAsync();

        var sessionId = cookie.Split('=')[1];
        var response = await host.Client.SendAsync(Get(WhoAmIPath, ("Cookie", await host.CreateSessionCookieAsync(sessionId))));

        Assert.Equal($"{expectedName}|{expectedAdmin}", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task UserInfo_WithUnreadableIdToken_StillAuthenticatesTheSession()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client.SendAsync(Get("/TokenHandler/userinfo", ("Cookie", await host.CreateSessionCookieAsync("unreadable-id-token"))));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var profile = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.Null, profile.RootElement.GetProperty("sub").ValueKind);
        Assert.Empty(profile.RootElement.GetProperty("roles").EnumerateArray());
    }

    [Fact]
    public async Task Endpoints_UseTheHostsRegisteredServices()
    {
        var login = new Mock<ILoginService>();
        login.Setup(service => service.LoginAsync(It.IsAny<HttpContext>()))
            .ReturnsAsync(Results.Text("custom login"));
        var logout = new Mock<ILogoutService>();
        logout.Setup(service => service.LogoutAsync(It.IsAny<HttpContext>()))
            .ReturnsAsync(Results.Text("custom logout"));
        var userInfo = new Mock<IUserInfoService>();
        userInfo.Setup(service => service.GetUserInfoAsync(It.Is<HttpContext>(context => context.User.Identity!.IsAuthenticated && context.User.Identity.Name == "ticket-alice" && context.User.IsInRole("admin") && context.Request.Headers.Authorization == "Bearer access-token-1")))
            .ReturnsAsync(Results.Text("custom profile"));

        await using var host = await StartHostAsync(configureServices: services =>
        {
            services.AddScoped<ILoginService>(_ => login.Object);
            services.AddScoped<ILogoutService>(_ => logout.Object);
            services.AddScoped<IUserInfoService>(_ => userInfo.Object);
        });

        var loginResponse = await host.Client.GetAsync("/TokenHandler/login?returnUrl=/home");
        var logoutResponse = await host.Client.PostAsync("/TokenHandler/logout", null);
        var cookie = await host.CreateSessionCookieAsync("session-1");
        var userInfoRequest = Get("/TokenHandler/userinfo", ("Cookie", cookie));
        userInfoRequest.Headers.TryAddWithoutValidation("Authorization", "Bearer caller-token");
        var userInfoResponse = await host.Client.SendAsync(userInfoRequest);
        var unauthorized = await host.Client.GetAsync("/TokenHandler/userinfo");

        Assert.Equal("custom login", await loginResponse.Content.ReadAsStringAsync());
        Assert.Equal("custom logout", await logoutResponse.Content.ReadAsStringAsync());
        Assert.Equal("custom profile", await userInfoResponse.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        login.Verify(service => service.LoginAsync(It.IsAny<HttpContext>()), Times.Once);
        logout.Verify(service => service.LogoutAsync(It.IsAny<HttpContext>()), Times.Once);
        userInfo.Verify(service => service.GetUserInfoAsync(It.IsAny<HttpContext>()), Times.Once);
    }

    [Fact]
    public async Task CustomRoutes_ServeLoginAndLeaveTheDefaultRouteToTheCatchAll()
    {
        await using var host = await StartHostAsync(configure: options =>
        {
            options.EndpointOptions.RoutePrefix = "/bff";
            options.EndpointOptions.LoginPath = "sign-in";
        });

        var login = await host.Client.GetAsync("/bff/sign-in");
        // With a session, as the catch-all route (the proxy) needs one.
        var defaultRoute = await host.Client.SendAsync(Get("/TokenHandler/login", ("Cookie", await host.CreateSessionCookieAsync("session-1"))));

        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.StartsWith(IdpAuthorizationEndpoint, login.Headers.Location?.ToString());
        Assert.Equal(Proxied, await defaultRoute.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task FallbackPolicy_DoesNotBlockLogin()
    {
        await using var host = await StartHostAsync(authorization: options => options.FallbackPolicy = SignedInWithCookie);

        var response = await host.Client.GetAsync("/TokenHandler/login");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(IdpAuthorizationEndpoint, response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task UnqualifiedChallenge_UsesTheFrameworkDefaultCookieLoginPath()
    {
        await using var host = await StartHostAsync(
            authorization: options => options.FallbackPolicy = SignedInWithCookie);

        var response = await host.Client.GetAsync("/TokenHandler/something-else");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Account/Login", response.Headers.Location?.AbsolutePath);
    }

    [Fact]
    public async Task SlidingCookieTicket_RenewsAcrossInstancesWithSharedRedisKeys()
    {
        var redis = TestRedisConnection.Create();
        var storage = new InMemoryTokenStorage();
        await using var issuer = await StartHostAsync(sharedStorage: storage, sharedRedis: redis);
        await using var receiver = await StartHostAsync(sharedStorage: storage, sharedRedis: redis);
        var issueCookiesResponse = await issuer.Client.GetAsync("/_tests/create-sliding-cookie");
        Assert.Equal(HttpStatusCode.OK, issueCookiesResponse.StatusCode);

        var initialCookies = issueCookiesResponse.Headers.GetValues("Set-Cookie")
            .Select(cookie => SetCookieHeaderValue.Parse(cookie))
            .ToArray();
        var sessionCookie = Assert.Single(initialCookies, cookie => cookie.Name.ToString() == "session-id");
        Assert.Null(sessionCookie.Expires);
        Assert.Equal(TimeSpan.FromDays(14), sessionCookie.MaxAge);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/_tests/protected");
        request.Headers.TryAddWithoutValidation(
            "Cookie",
            $"{sessionCookie.Name}={sessionCookie.Value}");
        var response = await receiver.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Bearer access-token-1", await response.Content.ReadAsStringAsync());

        var renewedCookies = response.Headers.GetValues("Set-Cookie")
            .Select(cookie => SetCookieHeaderValue.Parse(cookie))
            .ToArray();
        var renewedSessionCookie = Assert.Single(renewedCookies, cookie => cookie.Name.ToString() == "session-id");
        Assert.Null(renewedSessionCookie.Expires);
        Assert.Equal(TimeSpan.FromDays(14), renewedSessionCookie.MaxAge);

        var renewedCookie = ("Cookie", $"{renewedSessionCookie.Name}={renewedSessionCookie.Value}");
        var afterRenewal = await issuer.Client.SendAsync(Get("/_tests/protected", renewedCookie));
        Assert.Equal(HttpStatusCode.OK, afterRenewal.StatusCode);

        var ticket = await issuer.App.Services.GetRequiredService<ITicketStorageService>().GetAsync("session-1");
        Assert.NotNull(ticket);
        var unreadableTicket = ticket.ToArray();
        unreadableTicket[^1] ^= 1;
        await issuer.App.Services.GetRequiredService<ITicketStorageService>().StoreAsync("session-1", unreadableTicket, expiresAt: null);
        var afterTampering = await receiver.Client.SendAsync(Get("/TokenHandler/userinfo", renewedCookie));
        Assert.Equal(HttpStatusCode.Unauthorized, afterTampering.StatusCode);
    }

    [Fact]
    public async Task Logout_RemovesTheSessionAndRedirectsToTheEndSessionEndpoint()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client.SendAsync(Post("/TokenHandler/logout", ("Cookie", await host.CreateSessionCookieAsync("session-1"))));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(IdpEndSessionEndpoint, response.Headers.Location?.ToString());
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), cookie => cookie.StartsWith("session-id=;"));
        Assert.DoesNotContain(response.Headers.GetValues("Set-Cookie"), cookie => cookie.StartsWith(".AspNetCore.Cookies=;"));
        Assert.False(host.Storage.Sessions.ContainsKey("session-1"));
    }

    [Fact]
    public async Task Logout_SendsTheStoredIdTokenAsIdTokenHint()
    {
        await using var host = await StartHostAsync();
        var storedIdToken = host.Storage.Sessions["session-1"].IdToken;

        var response = await host.Client.SendAsync(Post("/TokenHandler/logout", ("Cookie", await host.CreateSessionCookieAsync("session-1"))));

        var query = System.Web.HttpUtility.ParseQueryString(response.Headers.Location!.Query);
        Assert.Equal(storedIdToken, query["id_token_hint"]);
    }

    [Fact]
    public async Task Logout_RevokesTheSessionsRefreshTokenAtTheIdentityProvider()
    {
        await using var host = await StartHostAsync();

        await host.Client.SendAsync(Post("/TokenHandler/logout", ("Cookie", await host.CreateSessionCookieAsync("session-1"))));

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

        var response = await host.Client.SendAsync(Post("/TokenHandler/logout", ("Cookie", await host.CreateSessionCookieAsync("session-1"))));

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

    [Theory]
    [InlineData(null, false)]
    [InlineData("/login-error", false)]
    [InlineData("https://frontend.example/login-error?reason=login_failed", true)]
    public async Task Login_WithMissingCorrelationCookie_RecoversAndAllowsAFreshLogin(string? redirectUri, bool hasExistingSession)
    {
        await using var host = await StartHostAsync(configure: options => options.LoginFailureRedirectUri = redirectUri);
        var existingSessionCookie = hasExistingSession ? await host.CreateSessionCookieAsync("session-1") : null;
        var originalSessionIds = host.Storage.Sessions.Keys.Order().ToArray();
        var challenge = await host.Client.GetAsync("/TokenHandler/login?returnUrl=/home");
        Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
        var authorizeQuery = System.Web.HttpUtility.ParseQueryString(challenge.Headers.Location!.Query);
        Assert.False(string.IsNullOrEmpty(authorizeQuery["state"]));

        // Simulate a callback after the browser dropped the correlation cookie.
        using var callback = new HttpRequestMessage(HttpMethod.Post, "/signin-oidc?returnUrl=https%3A%2F%2Fevil.test")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["code"] = "expired-attempt",
                ["state"] = authorizeQuery["state"]!
            })
        };
        if (existingSessionCookie is not null)
            callback.Headers.TryAddWithoutValidation("Cookie", existingSessionCookie);

        var response = await host.Client.SendAsync(callback);

        Assert.Equal(redirectUri is null ? HttpStatusCode.BadRequest : HttpStatusCode.Redirect, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(redirectUri, response.Headers.Location?.OriginalString);
        if (redirectUri is null)
            Assert.Contains("sign in again", await response.Content.ReadAsStringAsync());
        Assert.False(response.Headers.Contains("Set-Cookie"));
        Assert.Equal(originalSessionIds, host.Storage.Sessions.Keys.Order().ToArray());
        Assert.Empty(host.Idp.Requests);

        if (existingSessionCookie is not null)
        {
            var userInfo = await host.Client.SendAsync(Get("/TokenHandler/userinfo", ("Cookie", existingSessionCookie)));
            Assert.Equal(HttpStatusCode.OK, userInfo.StatusCode);
        }

        // The user explicitly starts a new login and returns with the fresh cookies and state.
        var retry = await host.Client.GetAsync("/TokenHandler/login");
        Assert.Equal(HttpStatusCode.Redirect, retry.StatusCode);
        var retryQuery = System.Web.HttpUtility.ParseQueryString(retry.Headers.Location!.Query);
        Assert.NotEqual(authorizeQuery["state"], retryQuery["state"]);
        Assert.NotEqual(CookieHeader(challenge), CookieHeader(retry));
        host.Idp.Nonce = retryQuery["nonce"];
        using var retryCallback = new HttpRequestMessage(HttpMethod.Post, "/signin-oidc")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["code"] = "auth-code",
                ["state"] = retryQuery["state"]!
            })
        };
        retryCallback.Headers.TryAddWithoutValidation("Cookie", CookieHeader(retry));
        var retryResponse = await host.Client.SendAsync(retryCallback);

        Assert.Equal(HttpStatusCode.Redirect, retryResponse.StatusCode);
        Assert.Equal("/", retryResponse.Headers.Location?.OriginalString);
        var newSession = Assert.Single(host.Storage.Sessions, session => session.Value.AccessToken == StubIdentityProvider.AccessToken);
        Assert.NotNull(CookieValue(retryResponse.Headers.GetValues("Set-Cookie"), "session-id"));
        Assert.NotNull(await host.App.Services.GetRequiredService<SessionStore>().RetrieveAsync(newSession.Key));
    }

    [Theory]
    [InlineData("email", "custom_roles", "carol@example.test")]
    [InlineData("preferred_username", "roles", "carol")]
    public async Task Login_UsesConfiguredClaimsInCookieAndUserInfo(string nameClaim, string roleClaim, string expectedName)
    {
        await using var host = await StartHostAsync(configure: options =>
        {
            var configureOidc = options.ConfigureOidcOptions;
            options.ConfigureOidcOptions = oidc =>
            {
                configureOidc!(oidc);
                oidc.MapInboundClaims = false;
                oidc.TokenValidationParameters.NameClaimType = nameClaim;
                oidc.TokenValidationParameters.RoleClaimType = roleClaim;
            };
        });
        host.Idp.AdditionalIdTokenClaims["email"] = "carol@example.test";
        host.Idp.AdditionalIdTokenClaims[roleClaim] = new[] { "user", "reader" };
        var challenge = await host.Client.GetAsync("/TokenHandler/login");
        var query = System.Web.HttpUtility.ParseQueryString(challenge.Headers.Location!.Query);
        host.Idp.Nonce = query["nonce"];
        using var callback = new HttpRequestMessage(HttpMethod.Post, "/signin-oidc")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["code"] = "auth-code",
                ["state"] = query["state"]!
            })
        };
        callback.Headers.TryAddWithoutValidation("Cookie", CookieHeader(challenge));
        using var response = await host.Client.SendAsync(callback);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var session = CookieValue(response.Headers.GetValues("Set-Cookie"), "session-id");
        Assert.NotNull(session);
        var cookie = ("Cookie", $"session-id={session}");
        using var identity = await host.Client.SendAsync(Get(WhoAmIPath, cookie));
        Assert.Equal(HttpStatusCode.OK, identity.StatusCode);
        Assert.Equal($"{expectedName}|False", await identity.Content.ReadAsStringAsync());
        using var role = await host.Client.SendAsync(Get("/_tests/user-role", cookie));
        Assert.Equal(HttpStatusCode.OK, role.StatusCode);
        using var userInfo = await host.Client.SendAsync(Get("/TokenHandler/userinfo", cookie));
        Assert.Equal(HttpStatusCode.OK, userInfo.StatusCode);
        using var profile = JsonDocument.Parse(await userInfo.Content.ReadAsStringAsync());
        Assert.Equal(new[] { "user", "reader" }, profile.RootElement.GetProperty("roles").EnumerateArray().Select(value => value.GetString()).ToArray());
    }

    [Fact]
    public async Task Login_WithIdentityProviderError_RetainsExistingFailureHandling()
    {
        await using var host = await StartHostAsync(configure: options => options.LoginFailureRedirectUri = "/login-error");
        var challenge = await host.Client.GetAsync("/TokenHandler/login");
        var authorizeQuery = System.Web.HttpUtility.ParseQueryString(challenge.Headers.Location!.Query);
        using var callback = new HttpRequestMessage(HttpMethod.Post, "/signin-oidc")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["error"] = "server_error",
                ["state"] = authorizeQuery["state"]!
            })
        };
        callback.Headers.TryAddWithoutValidation("Cookie", CookieHeader(challenge));

        var exception = await Assert.ThrowsAsync<AuthenticationFailureException>(() => host.Client.SendAsync(callback));

        Assert.IsType<OpenIdConnectProtocolException>(exception.InnerException);
        Assert.Empty(host.Idp.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Login_ApprovedHintsOverrideDefaultsOnlyForTheirChallenge(bool enablePar)
    {
        await using var host = await StartHostAsync(enablePar: enablePar, configure: options =>
        {
            options.AllowedOidcParameters = ["acr_values", "kc_idp_hint"];
            var configureOidc = options.ConfigureOidcOptions;
            options.ConfigureOidcOptions = oidc =>
            {
                configureOidc!(oidc);
                oidc.AdditionalAuthorizationParameters["acr_values"] = "default";
            };
        });

        async Task<System.Collections.Specialized.NameValueCollection> Challenge(string query)
        {
            using var response = await host.Client.GetAsync("/TokenHandler/login" + query);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            return System.Web.HttpUtility.ParseQueryString(response.Headers.Location!.Query);
        }

        var first = await Challenge("?acr_values=example%20mfa&kc_idp_hint=partner&state=spoof&client_id=spoof&redirect_uri=spoof&response_type=spoof&nonce=spoof&code_challenge=spoof&unused=ignored");
        var second = await Challenge("?acr_values=&ACR_VALUES=duplicate");
        var concurrent = await Task.WhenAll(Challenge("?acr_values=one"), Challenge("?acr_values=two"));
        var messages = enablePar
            ? host.Idp.Requests.Where(request => request.Uri == IdpParEndpoint).Select(request => request.Form).ToArray()
            : new[] { first, second, concurrent[0], concurrent[1] };

        Assert.Equal(4, messages.Length);
        Assert.Equal("example mfa", messages[0]["acr_values"]);
        Assert.Equal("partner", messages[0]["kc_idp_hint"]);
        Assert.Equal("default", messages[1]["acr_values"]);
        Assert.Null(messages[1]["kc_idp_hint"]);
        Assert.Equal(new[] { "one", "two" }, messages.Skip(2).Select(message => message["acr_values"]).Order().ToArray());
        foreach (var message in messages)
        {
            Assert.Equal("bff", message["client_id"]);
            Assert.Equal("code", message["response_type"]);
            Assert.EndsWith("/signin-oidc", message["redirect_uri"]);
            Assert.NotNull(message["state"]);
            Assert.NotEqual("spoof", message["state"]);
            Assert.NotNull(message["nonce"]);
            Assert.NotEqual("spoof", message["nonce"]);
            Assert.NotNull(message["code_challenge"]);
            Assert.NotEqual("spoof", message["code_challenge"]);
            Assert.Null(message["unused"]);
            Assert.Null(message["returnUrl"]);
        }

        if (enablePar)
            Assert.Equal("urn:example:request", first["request_uri"]);
    }

    [Theory]
    [InlineData(false, null, "/")]
    [InlineData(false, "/home?tab=profile#details", "/home?tab=profile#details")]
    [InlineData(true, "/dashboard/profile", "/dashboard/profile")]
    [InlineData(true, "https://frontend.example/app/orders?sort=date#latest", "https://frontend.example/app/orders?sort=date#latest")]
    [InlineData(false, "https://frontend.example/app/orders", "/")]
    [InlineData(true, "https://frontend.example/application", "/")]
    public async Task Login_PutsNoTokenInAnyCookie_AndStoresTheTokensForTheSession(bool allowExternal, string? returnUrl, string expected)
    {
        await using var host = await StartHostAsync(configure: options =>
        {
            options.AllowedRedirectUrls = allowExternal ? ["https://frontend.example/app"] : [];
            options.AllowedOidcParameters = ["acr_values"];
        });

        // Start the code flow: the BFF redirects to the IdP and sets its correlation and nonce cookies.
        var challenge = await host.Client.GetAsync("/TokenHandler/login?acr_values=partner%20mfa"
            + (returnUrl is null ? "" : "&returnUrl=" + Uri.EscapeDataString(returnUrl)));
        var authorizeQuery = System.Web.HttpUtility.ParseQueryString(challenge.Headers.Location!.Query);
        Assert.Equal("partner mfa", authorizeQuery["acr_values"]);
        host.Idp.Nonce = authorizeQuery["nonce"];

        // The IdP posts the code back (form_post); the BFF redeems it at the stub token endpoint.
        var callback = new HttpRequestMessage(HttpMethod.Post, "/signin-oidc?returnUrl=https%3A%2F%2Fevil.test")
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
        Assert.Equal(expected, response.Headers.Location?.OriginalString);
        var setCookies = response.Headers.GetValues("Set-Cookie").ToList();
        var storedSession = host.Storage.Sessions.Single(session => session.Value.AccessToken == StubIdentityProvider.AccessToken);
        var sessionId = storedSession.Key;
        var stored = storedSession.Value;
        Assert.Equal(StubIdentityProvider.AccessToken, stored.AccessToken);
        Assert.Equal(StubIdentityProvider.RefreshToken, stored.RefreshToken);
        var ticketBytes = await host.App.Services.GetRequiredService<ITicketStorageService>().GetAsync(sessionId);
        Assert.NotNull(ticketBytes);
        Assert.Null(TicketSerializer.Default.Deserialize(ticketBytes));
        var ticket = await host.App.Services.GetRequiredService<SessionStore>().RetrieveAsync(sessionId);
        Assert.Equal(sessionId, ticket?.Principal.FindFirst(SessionIdClaimType)?.Value);

        Assert.DoesNotContain(setCookies, cookie =>
            cookie.Contains(StubIdentityProvider.AccessToken) || cookie.Contains(StubIdentityProvider.RefreshToken));
        var sessionCookie = CookieValue(setCookies, "session-id");
        Assert.NotNull(sessionCookie);
        Assert.DoesNotContain(setCookies, cookie => cookie.StartsWith(".AspNetCore.Cookies="));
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

        var response = await host.Client.SendAsync(Post("/TokenHandler/logout", ("Cookie", await host.CreateSessionCookieAsync("session-1"))));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("https://localhost:3000/", response.Headers.Location?.ToString());
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), cookie => cookie.StartsWith("session-id=;"));
        Assert.False(host.Storage.Sessions.ContainsKey("session-1"));
    }

    [Theory]
    [InlineData("POST", "/TokenHandler/login", "GET")]
    [InlineData("HEAD", "/TokenHandler/login", "GET")]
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

        var response = await host.Client.SendAsync(Get("/TokenHandler/something-else", ("Cookie", await host.CreateSessionCookieAsync("session-1"))));

        Assert.Equal(Proxied, await response.Content.ReadAsStringAsync());
    }

    // Why the docs tell hosts that call UseRouting themselves to call UseAuthorization after it: WebApplication's
    // automatically added UseAuthorization then runs before routing and can't see any endpoint's metadata.
    [Fact]
    public async Task WithoutUseAuthorizationAfterUseRouting_UserInfoFails()
    {
        await using var host = await StartHostAsync(useAuthorizationAfterRouting: false);
        var sessionCookie = await host.CreateSessionCookieAsync("session-1");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.Client.SendAsync(Get("/TokenHandler/userinfo", ("Cookie", sessionCookie))));

        Assert.Contains("authorization", exception.Message);
    }

    [Fact]
    public async Task WithoutUseAuthorizationAfterUseRouting_FallbackPolicyBlocksLogin()
    {
        await using var host = await StartHostAsync(
            authorization: options => options.FallbackPolicy = SignedInWithCookie,
            useAuthorizationAfterRouting: false);

        var response = await host.Client.GetAsync("/TokenHandler/login");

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

    [Fact]
    public async Task Middleware_UsesTheHostTokenService()
    {
        var tokenService = new Mock<ITokenService>();
        tokenService.Setup(service => service.GetAccessToken("session-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync("host-access-token");
        await using var host = await StartHostAsync(tokenService: tokenService.Object);
        var cookie = await host.CreateSessionCookieAsync("session-1");

        var response = await host.Client.SendAsync(Get("/_tests/protected", ("Cookie", cookie)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Bearer host-access-token", await response.Content.ReadAsStringAsync());
        tokenService.Verify(service => service.GetAccessToken("session-1", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExistingTicket_RenewsWithTheSameSessionIdAndRevokesBeforeRemoval()
    {
        const string sessionId = "session-1";
        const string ticketKey = "token-handler:ticket:session-1";
        const string refreshToken = "existing-refresh-token";
        await using var host = await StartHostAsync(useRealTokenStorage: true);
        var storage = host.App.Services.GetRequiredService<ITokenStorageService>();
        var cache = host.App.Services.GetRequiredService<IDistributedCache>();
        await storage.StoreAsync(sessionId, new OpenIdConnectMessage
        {
            AccessToken = "existing-access-token",
            RefreshToken = refreshToken
        });
        var issueResponse = await host.Client.GetAsync("/_tests/create-sliding-cookie");
        issueResponse.EnsureSuccessStatusCode();

        var sessionStore = host.App.Services.GetRequiredService<SessionStore>();
        var existingTicket = await sessionStore.RetrieveAsync(sessionId);
        Assert.NotNull(existingTicket);

        var response = await host.Client.SendAsync(Get("/_tests/protected", ("Cookie", CookieHeader(issueResponse))));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Bearer existing-access-token", await response.Content.ReadAsStringAsync());
        var renewedBytes = await cache.GetAsync(ticketKey);
        Assert.NotNull(renewedBytes);
        Assert.Null(TicketSerializer.Default.Deserialize(renewedBytes));
        var renewedTicket = await sessionStore.RetrieveAsync(sessionId);
        Assert.NotNull(renewedTicket);
        Assert.Equal(sessionId, renewedTicket.Principal.FindFirst(SessionIdClaimType)?.Value);
        Assert.True(renewedTicket.Properties.ExpiresUtc > existingTicket.Properties.ExpiresUtc);
        Assert.Equal(new[] { sessionId }, await storage.GetSessionIdsAsync());

        var sessionPresentDuringRevocation = false;
        host.Idp.OnRevocation = async () =>
        {
            sessionPresentDuringRevocation = await cache.GetAsync(ticketKey) is not null
                && (await storage.GetAsync(sessionId))?.RefreshToken == refreshToken
                && (await storage.GetSessionIdsAsync()).Contains(sessionId);
        };
        var logout = await host.Client.SendAsync(Post("/TokenHandler/logout", ("Cookie", CookieHeader(response))));

        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        var revocation = Assert.Single(host.Idp.Requests, request => request.Uri == IdpRevocationEndpoint);
        Assert.Equal(refreshToken, revocation.Form["token"]);
        Assert.True(sessionPresentDuringRevocation);
        Assert.Null(await cache.GetAsync(ticketKey));
        Assert.Null(await storage.GetAsync(sessionId));
        Assert.Empty(await storage.GetSessionIdsAsync());
    }

    private static async Task<TestHost> StartHostAsync(
        Action<AuthorizationOptions>? authorization = null,
        Action<TokenHandlerOptions>? configure = null,
        bool useAuthorizationAfterRouting = true,
        string? endSessionEndpoint = IdpEndSessionEndpoint,
        string authenticationCookieName = "session-id",
        ITokenService? tokenService = null,
        bool useRealTokenStorage = false,
        InMemoryTokenStorage? sharedStorage = null,
        IConnectionMultiplexer? sharedRedis = null,
        Action<IServiceCollection>? configureServices = null, bool useRealTokenService = false, bool enablePar = false)
    {
        // Production pins the behavior: in Development WebApplication would add the developer exception page.
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseTestServer();

        // Registered before AddTokenHandler, whose TryAdd registrations then keep these.
        var storage = sharedStorage ?? new InMemoryTokenStorage();
        builder.Services.AddSingleton(sharedRedis ?? TestRedisConnection.Create());
        storage.Sessions["session-1"] = new OpenIdConnectMessage { AccessToken = "access-token-1", RefreshToken = "refresh-token-1", IdToken = IdToken("alice", "user") };
        storage.Sessions["admin-session"] = new OpenIdConnectMessage { AccessToken = "access-token-2", IdToken = IdToken("bob", "admin") };
        storage.Sessions["unreadable-id-token"] = new OpenIdConnectMessage { AccessToken = "access-token-3", IdToken = "not-a-jwt" };
        if (!useRealTokenStorage)
        {
            builder.Services.AddSingleton(storage);
            builder.Services.AddSingleton<ITokenStorageService>(storage);
            builder.Services.AddSingleton<ITicketStorageService, InMemoryTicketStorage>();
        }
        if (tokenService is not null)
        {
            builder.Services.AddSingleton(tokenService);
        }
        else if (!useRealTokenService)
        {
            builder.Services.AddSingleton<ITokenService, StorageBackedTokenService>();
        }

        if (useRealTokenStorage)
        {
            var handle = new Mock<IDistributedSynchronizationHandle>();
            handle.SetupGet(item => item.HandleLostToken).Returns(CancellationToken.None);
            handle.Setup(item => item.DisposeAsync()).Returns(ValueTask.CompletedTask);
            var distributedLock = new Mock<IDistributedLock>();
            distributedLock.Setup(item => item.AcquireAsync(It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
                .Returns(new ValueTask<IDistributedSynchronizationHandle>(handle.Object));
            var lockProvider = new Mock<IDistributedLockProvider>();
            lockProvider.Setup(item => item.CreateLock(It.IsAny<string>())).Returns(distributedLock.Object);
            builder.Services.AddSingleton(lockProvider.Object);
        }

        configureServices?.Invoke(builder.Services);
        builder.Services.AddTokenHandler(options =>
        {
            options.CacheOptions.RedisConnectionString = "redis.example:6379";
            options.CookieOptions.Name = authenticationCookieName;
            options.ConfigureOidcOptions = oidcOptions =>
            {
                oidcOptions.Authority = "https://idp.test/realms/poc";
                oidcOptions.ClientId = "bff";
                oidcOptions.ClientSecret = "secret";
            };
            configure?.Invoke(options);
        });
        if (useRealTokenStorage)
        {
            builder.Services.AddSingleton<IDistributedCache, MemoryDistributedCache>();
        }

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
            if (enablePar)
                configuration.PushedAuthorizationRequestEndpoint = IdpParEndpoint;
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

        app.MapGet("/_tests/create-cookie/{sessionId}", async (string sessionId, HttpContext context) =>
        {
            var now = DateTimeOffset.UtcNow;
            var identity = new ClaimsIdentity([new Claim(SessionIdClaimType, sessionId), new Claim("preferred_username", sessionId == "admin-session" ? "ticket-bob" : "ticket-alice"), new Claim("roles", sessionId == "admin-session" ? "user" : "admin")], "Cookies", "preferred_username", "roles");
            await context.SignInAsync("Cookies", new ClaimsPrincipal(identity), new AuthenticationProperties
            {
                IssuedUtc = now,
                ExpiresUtc = now.AddDays(14)
            });
            return Results.Ok();
        }).AllowAnonymous();

        app.MapGet("/_tests/create-sliding-cookie", async (HttpContext context) =>
        {
            var now = DateTimeOffset.UtcNow;
            var properties = new AuthenticationProperties
            {
                IssuedUtc = now.AddDays(-8),
                ExpiresUtc = now.AddDays(6)
            };
            var identity = new ClaimsIdentity([new Claim(SessionIdClaimType, "session-1")], "Cookies");
            await context.SignInAsync(
                "Cookies",
                new ClaimsPrincipal(identity),
                properties);
            return Results.Ok();
        }).AllowAnonymous();
        app.MapGet("/_tests/protected", (HttpContext context) => context.Request.Headers.Authorization.ToString())
            .RequireAuthorization();
        app.MapGet(WhoAmIPath, (ClaimsPrincipal principal) =>
                $"{principal.Identity?.Name}|{principal.IsInRole("admin")}")
            .RequireAuthorization(new AuthorizationPolicyBuilder(CookieAuthenticationDefaults.AuthenticationScheme).RequireAuthenticatedUser().Build());
        app.MapGet("/_tests/user-role", () => Results.Ok())
            .RequireAuthorization(new AuthorizationPolicyBuilder(CookieAuthenticationDefaults.AuthenticationScheme).RequireRole("user").Build());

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
        public Func<Task>? OnRevocation { get; set; }
        public string? Nonce { get; set; }
        public Dictionary<string, object> AdditionalIdTokenClaims { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!.GetLeftPart(UriPartial.Path);
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Enqueue((uri, System.Web.HttpUtility.ParseQueryString(body)));
            if (uri == IdpRevocationEndpoint && OnRevocation is not null)
            {
                await OnRevocation();
            }

            return uri switch
            {
                IdpParEndpoint => new HttpResponseMessage(HttpStatusCode.Created)
                {
                    Content = new StringContent("""{"request_uri":"urn:example:request","expires_in":60}""",
                        System.Text.Encoding.UTF8, "application/json")
                },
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
                Claims = new Dictionary<string, object>(AdditionalIdTokenClaims)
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
        public async Task<string> CreateSessionCookieAsync(string sessionId)
        {
            var response = await Client.GetAsync($"/_tests/create-cookie/{Uri.EscapeDataString(sessionId)}");
            response.EnsureSuccessStatusCode();
            var cookie = SetCookieHeaderValue.Parse(response.Headers.GetValues("Set-Cookie").Single());
            return $"{cookie.Name}={cookie.Value}";
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }
    }

    private sealed class InMemoryTokenStorage : ITokenStorageService
    {
        public ConcurrentDictionary<string, OpenIdConnectMessage> Sessions { get; } = new();
        public ConcurrentDictionary<string, byte[]> Tickets { get; } = new();

        public async Task<string> StoreAsync(OpenIdConnectMessage tokenResponse, CancellationToken cancellationToken = default)
        {
            var sessionId = Guid.NewGuid().ToString();
            await StoreAsync(sessionId, tokenResponse, cancellationToken);
            return sessionId;
        }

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

    private sealed class StorageBackedTokenService : ITokenService
    {
        private readonly ITokenStorageService _storage;
        private readonly TokenService _lifecycleService;

        public StorageBackedTokenService(
            ITokenStorageService storage,
            IHttpClientFactory httpClientFactory,
            Microsoft.Extensions.Options.IOptions<TokenHandlerOptions> options,
            Microsoft.Extensions.Options.IOptionsMonitor<OpenIdConnectOptions> oidcOptions,
            AppForeach.TokenHandler.Tokens.IDateTimeProvider dateTimeProvider)
        {
            _storage = storage;
            _lifecycleService = new TokenService(storage, httpClientFactory, options, oidcOptions, dateTimeProvider);
        }

        public async Task<string?> GetAccessToken(string sessionId, CancellationToken cancellationToken = default) =>
            (await _storage.GetAsync(sessionId, cancellationToken))?.AccessToken;

        public bool ShouldRefresh(OpenIdConnectMessage tokenResponse) => false;

        public Task<OpenIdConnectMessage?> RefreshAsync(OpenIdConnectMessage tokenResponse, CancellationToken cancellationToken = default) =>
            Task.FromResult<OpenIdConnectMessage?>(null);

        public Task<bool> RevokeRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default) =>
            _lifecycleService.RevokeRefreshTokenAsync(refreshToken, cancellationToken);
    }

    private sealed class InMemoryTicketStorage : ITicketStorageService
    {
        private readonly ConcurrentDictionary<string, byte[]> _tickets;

        public InMemoryTicketStorage(InMemoryTokenStorage storage) => _tickets = storage.Tickets;

        public Task StoreAsync(string sessionId, byte[] ticket, DateTimeOffset? expiresAt, CancellationToken cancellationToken = default)
        {
            _tickets[sessionId] = ticket;
            return Task.CompletedTask;
        }

        public Task<byte[]?> GetAsync(string sessionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_tickets.TryGetValue(sessionId, out var ticket) ? ticket : null);

        public Task RemoveAsync(string sessionId, CancellationToken cancellationToken = default)
        {
            _tickets.TryRemove(sessionId, out _);
            return Task.CompletedTask;
        }
    }
}
