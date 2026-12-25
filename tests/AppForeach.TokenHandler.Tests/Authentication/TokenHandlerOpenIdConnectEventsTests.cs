using AppForeach.TokenHandler.Authentication;
using AppForeach.TokenHandler.Authentication.Endpoints;
using AppForeach.TokenHandler.Configuration;
using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Tests.Common;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Moq;
using System.Security.Claims;

using static AppForeach.TokenHandler.Sessions.Extensions.SessionExtensions;
using static AppForeach.TokenHandler.Tests.Common.TestTokenHandlerRegistration;

namespace AppForeach.TokenHandler.Tests.Authentication;

public class TokenHandlerOpenIdConnectEventsTests
{
    [Theory]
    [InlineData(true, false, "token endpoint response")]
    [InlineData(false, false, "mutable claims identity")]
    [InlineData(false, true, "mutable claims identity")]
    public async Task OnTokenValidated_RejectsIncompleteContextBeforePersistingTokens(bool missingResponse, bool missingPrincipal, string expectedMessage)
    {
        var storage = new Mock<ITokenStorageService>(MockBehavior.Strict);
        var events = new TokenHandlerOpenIdConnectEvents(
            Microsoft.Extensions.Options.Options.Create(new TokenHandlerOptions()),
            storage.Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TokenHandlerOpenIdConnectEvents>.Instance);
        var context = new TokenValidatedContext(
            new DefaultHttpContext(),
            new AuthenticationScheme("oidc", "oidc", typeof(OpenIdConnectHandler)),
            new OpenIdConnectOptions(),
            missingPrincipal ? null! : missingResponse ? new ClaimsPrincipal(new ClaimsIdentity()) : new ClaimsPrincipal(),
            new AuthenticationProperties())
        {
            TokenEndpointResponse = missingResponse ? null : new OpenIdConnectMessage { AccessToken = "access" }
        };

        var exception = (await Should.ThrowAsync<InvalidOperationException>(() => events.TokenValidated(context))).ShouldBeOfType<InvalidOperationException>();

        exception.Message.ShouldContain(expectedMessage, Case.Sensitive);
        storage.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnTokenValidated_AssociatesSessionIdOnlyAfterTokenPersistence(bool storageFails)
    {
        var configuredEventInvoked = false;
        const string sessionId = "session-from-storage";
        var storage = new Mock<ITokenStorageService>();
        var save = storage.Setup(service => service.StoreAsync(It.IsAny<OpenIdConnectMessage>(), It.IsAny<CancellationToken>()));
        if (storageFails)
        {
            save.ThrowsAsync(new InvalidOperationException("Storage failed."));
        }
        else
        {
            save.ReturnsAsync(sessionId);
        }
        using var test = new OidcEventsContext(
            options => options.CookieOptions.Name = "custom-session",
            oidcOptions => oidcOptions.Events = new OpenIdConnectEvents
            {
                OnTokenValidated = context =>
                {
                    configuredEventInvoked = true;
                    return Task.CompletedTask;
                }
            },
            services => services.AddSingleton(storage.Object));
        var httpContext = test.HttpContext;
        var context = new TokenValidatedContext(
            httpContext,
            test.Scheme,
            test.Options,
            new ClaimsPrincipal(new ClaimsIdentity()),
            new AuthenticationProperties())
        {
            TokenEndpointResponse = new OpenIdConnectMessage { AccessToken = "access-token" },
            ProtocolMessage = new OpenIdConnectMessage()
        };

        if (storageFails)
        {
            (await Should.ThrowAsync<InvalidOperationException>(() => test.Events.TokenValidated(context))).ShouldBeOfType<InvalidOperationException>();
            context.Principal!.FindFirst(SessionIdClaimType).ShouldBeNull();
            (await Should.ThrowAsync<InvalidOperationException>(() =>
                new SessionStore(Mock.Of<ITicketStorageService>(), Mock.Of<ISessionService>(), new EphemeralDataProtectionProvider(), TestLockProvider.CreateSessionLocks(), Microsoft.Extensions.Logging.Abstractions.NullLogger<SessionStore>.Instance, Mock.Of<ITokenStorageService>())
                    .StoreAsync(new AuthenticationTicket(context.Principal, "Cookies")))).ShouldBeOfType<InvalidOperationException>();
            return;
        }

        await test.Events.TokenValidated(context);

        (context.Principal!.FindFirst(SessionIdClaimType)?.Value).ShouldBe(sessionId);
        storage.Verify(service => service.StoreAsync(context.TokenEndpointResponse, httpContext.RequestAborted), Times.Once);
        configuredEventInvoked.ShouldBeFalse();
        httpContext.Response.Headers.ContainsKey("Set-Cookie").ShouldBeFalse();
        (context.Properties?.IsPersistent ?? false).ShouldBeFalse();
        (context.Properties?.ExpiresUtc).ShouldBeNull();
        (context.Properties?.RedirectUri).ShouldBeNull();
    }

    [Theory]
    [InlineData(null, 400)]
    [InlineData("https://frontend.example/login-error", 302)]
    public async Task OnRemoteFailure_HandlesCorrelationFailure(string? redirectUri, int expectedStatus)
    {
        using var test = new OidcEventsContext(options => options.LoginFailureRedirectUri = redirectUri);
        var httpContext = test.HttpContext;
        var context = new RemoteFailureContext(httpContext,
            test.Scheme,
            test.Options, new AuthenticationFailureException("Correlation failed."));

        await test.Events.RemoteFailure(context);

        (context.Result?.Handled).ShouldBe(true);
        context.Response.StatusCode.ShouldBe(expectedStatus);
        context.Response.Headers.CacheControl.ToString().ShouldBe("no-store");
        context.Response.Headers.Location.ToString().ShouldBe(redirectUri ?? string.Empty);
    }

    [Fact]
    public async Task OnRemoteFailure_LeavesOtherFailuresUnhandled()
    {
        using var test = new OidcEventsContext(options => options.LoginFailureRedirectUri = "/login-error");
        var httpContext = test.HttpContext;
        var context = new RemoteFailureContext(httpContext,
            test.Scheme,
            test.Options, new AuthenticationFailureException("Token validation failed."));

        await test.Events.RemoteFailure(context);

        context.Result.ShouldBeNull();
        context.Response.Headers.ContainsKey("Location").ShouldBeFalse();
    }

    [Fact]
    public async Task OnRedirectToIdentityProvider_ForwardsOnlyApprovedProperties()
    {
        using var test = new OidcEventsContext(options => options.AllowedOidcParameters = ["acr_values", "prompt"]);
        var properties = new AuthenticationProperties();
        properties.SetParameter("acr_values", "mfa");
        properties.SetParameter("prompt", " ");
        properties.SetParameter("state", "spoof");
        properties.SetParameter("unused", "ignored");
        var context = new RedirectContext(
            test.HttpContext,
            test.Scheme,
            test.Options, properties)
        {
            ProtocolMessage = new OpenIdConnectMessage { State = "protected", Prompt = "login" }
        };

        await test.Events.RedirectToIdentityProvider(context);

        context.ProtocolMessage.GetParameter("acr_values").ShouldBe("mfa");
        context.ProtocolMessage.State.ShouldBe("protected");
        context.ProtocolMessage.Prompt.ShouldBe("login");
        context.ProtocolMessage.GetParameter("unused").ShouldBeNull();
    }

    [Fact]
    public async Task OnRedirectToIdentityProvider_WithNullAllowList_PreservesHostParameters()
    {
        using var test = new OidcEventsContext(options => options.AllowedOidcParameters = null!);
        var properties = new AuthenticationProperties();
        properties.SetParameter("prompt", "none");
        var context = new RedirectContext(new DefaultHttpContext(),
            test.Scheme, test.Options, properties)
        {
            ProtocolMessage = new OpenIdConnectMessage { Prompt = "login" }
        };

        await test.Events.RedirectToIdentityProvider(context);

        context.ProtocolMessage.Prompt.ShouldBe("login");
    }

    [Fact]
    public async Task OnRedirectToIdentityProviderForSignOut_SetsIdTokenHintFromTheParameter_AndReplacesTheHostHandler()
    {
        var configuredEventInvoked = false;
        using var test = new OidcEventsContext(
            configureOidcOptions: oidcOptions => oidcOptions.Events = new OpenIdConnectEvents
            {
                OnRedirectToIdentityProviderForSignOut = _ =>
                {
                    configuredEventInvoked = true;
                    return Task.CompletedTask;
                }
            });
        var properties = new AuthenticationProperties();
        properties.SetParameter(LogoutEndpoint.IdTokenHintParameter, "stored-id-token");
        var context = new RedirectContext(
            test.HttpContext,
            test.Scheme,
            test.Options,
            properties)
        {
            ProtocolMessage = new OpenIdConnectMessage()
        };

        await test.Events.RedirectToIdentityProviderForSignOut(context);

        context.ProtocolMessage.IdTokenHint.ShouldBe("stored-id-token");
        configuredEventInvoked.ShouldBeFalse();
        properties.Items.Keys.ShouldNotContain(LogoutEndpoint.IdTokenHintParameter);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData(null, true)]
    public async Task OnRedirectToIdentityProviderForSignOut_WithoutTheParameter_LeavesIdTokenHintAlone(string? idToken, bool missingProperties)
    {
        using var test = new OidcEventsContext();
        var properties = new AuthenticationProperties();
        properties.SetParameter(LogoutEndpoint.IdTokenHintParameter, idToken);
        var context = new RedirectContext(
            test.HttpContext,
            test.Scheme,
            test.Options,
            missingProperties ? null! : properties)
        {
            ProtocolMessage = new OpenIdConnectMessage { IdTokenHint = "host-id-token" }
        };

        await test.Events.RedirectToIdentityProviderForSignOut(context);

        context.Properties.ShouldNotBeNull();
        context.ProtocolMessage.IdTokenHint.ShouldBe("host-id-token");
    }

    [Fact]
    public async Task OnRedirectToIdentityProviderForSignOut_WithClearedProperties_PreservesHostIdTokenHint()
    {
        var events = new TokenHandlerOpenIdConnectEvents(
            Microsoft.Extensions.Options.Options.Create(new TokenHandlerOptions()),
            Mock.Of<ITokenStorageService>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TokenHandlerOpenIdConnectEvents>.Instance);
        var context = new RedirectContextWithClearedProperties();

        await events.RedirectToIdentityProviderForSignOut(context);

        context.ProtocolMessage.IdTokenHint.ShouldBe("host-id-token");
    }

    [Fact]
    public async Task BusyLoginReturnsServiceUnavailable()
    {
        var storage = new Mock<ITokenStorageService>();
        storage.Setup(service => service.StoreAsync(It.IsAny<OpenIdConnectMessage>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SessionLockUnavailableException(new TimeoutException()));
        using var test = new OidcEventsContext(configureServices: services => services.AddSingleton(storage.Object));
        var context = new TokenValidatedContext(test.HttpContext, test.Scheme, test.Options,
            new ClaimsPrincipal(new ClaimsIdentity()), new AuthenticationProperties())
        {
            TokenEndpointResponse = new OpenIdConnectMessage()
        };

        await test.Events.TokenValidated(context);

        test.HttpContext.Response.StatusCode.ShouldBe(StatusCodes.Status503ServiceUnavailable);
        context.Principal!.FindFirst(SessionIdClaimType).ShouldBeNull();
    }

    private sealed class OidcEventsContext : IDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly IServiceScope _scope;

        public OpenIdConnectOptions Options { get; }
        public TokenHandlerOpenIdConnectEvents Events { get; }
        public DefaultHttpContext HttpContext { get; }
        public AuthenticationScheme Scheme { get; } = new("oidc", "oidc", typeof(OpenIdConnectHandler));

        public OidcEventsContext(Action<TokenHandlerOptions>? configureOptions = null,
            Action<OpenIdConnectOptions>? configureOidcOptions = null,
            Action<IServiceCollection>? configureServices = null)
        {
            var services = new ServiceCollection();
            configureServices?.Invoke(services);
            RegisterTokenHandler(services, configureOptions, configureOidcOptions);
            _provider = services.BuildServiceProvider();
            Options = _provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("oidc");
            _scope = _provider.CreateScope();
            Events = _scope.ServiceProvider.GetRequiredService(Options.EventsType!).ShouldBeOfType<TokenHandlerOpenIdConnectEvents>();
            HttpContext = new DefaultHttpContext { RequestServices = _scope.ServiceProvider };
        }

        public void Dispose()
        {
            _scope.Dispose();
            _provider.Dispose();
        }
    }

    private sealed class RedirectContextWithClearedProperties : RedirectContext
    {
        public RedirectContextWithClearedProperties()
            : base(new DefaultHttpContext(), new AuthenticationScheme("oidc", "oidc", typeof(OpenIdConnectHandler)),
                new OpenIdConnectOptions(), new AuthenticationProperties())
        {
            Properties = null!;
            ProtocolMessage = new OpenIdConnectMessage { IdTokenHint = "host-id-token" };
        }
    }
}
