using AppForeach.TokenHandler.Authentication;
using AppForeach.TokenHandler.Authentication.Endpoints;
using AppForeach.TokenHandler.Configuration.Options;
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

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => events.TokenValidated(context));

        Assert.Contains(expectedMessage, exception.Message);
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
        var services = new ServiceCollection();
        services.AddSingleton(storage.Object);
        RegisterTokenHandler(
            services,
            options => options.CookieOptions.Name = "custom-session",
            oidcOptions => oidcOptions.Events = new OpenIdConnectEvents
            {
                OnTokenValidated = context =>
                {
                    configuredEventInvoked = true;
                    return Task.CompletedTask;
                }
            });
        using var serviceProvider = services.BuildServiceProvider();
        var oidcOptions = serviceProvider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("oidc");
        using var scope = serviceProvider.CreateScope();
        var events = Assert.IsType<TokenHandlerOpenIdConnectEvents>(scope.ServiceProvider.GetRequiredService(oidcOptions.EventsType!));
        var httpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var context = new TokenValidatedContext(
            httpContext,
            new AuthenticationScheme("oidc", "oidc", typeof(OpenIdConnectHandler)),
            oidcOptions,
            new ClaimsPrincipal(new ClaimsIdentity()),
            new AuthenticationProperties())
        {
            TokenEndpointResponse = new OpenIdConnectMessage { AccessToken = "access-token" },
            ProtocolMessage = new OpenIdConnectMessage()
        };

        if (storageFails)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => events.TokenValidated(context));
            Assert.Null(context.Principal!.FindFirst(SessionIdClaimType));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                new SessionStore(Mock.Of<ITicketStorageService>(), Mock.Of<ISessionService>(), new EphemeralDataProtectionProvider(), TestLockProvider.CreateSessionLocks())
                    .StoreAsync(new AuthenticationTicket(context.Principal, "Cookies")));
            return;
        }

        await events.TokenValidated(context);

        Assert.Equal(sessionId, context.Principal!.FindFirst(SessionIdClaimType)?.Value);
        storage.Verify(service => service.StoreAsync(context.TokenEndpointResponse, httpContext.RequestAborted), Times.Once);
        Assert.False(configuredEventInvoked);
        Assert.False(httpContext.Response.Headers.ContainsKey("Set-Cookie"));
        Assert.False(context.Properties?.IsPersistent ?? false);
        Assert.Null(context.Properties?.ExpiresUtc);
        Assert.Null(context.Properties?.RedirectUri);
    }

    [Theory]
    [InlineData(null, 400)]
    [InlineData("https://frontend.example/login-error", 302)]
    public async Task OnRemoteFailure_HandlesCorrelationFailure(string? redirectUri, int expectedStatus)
    {
        var services = new ServiceCollection();
        RegisterTokenHandler(services, options => options.LoginFailureRedirectUri = redirectUri);
        using var provider = services.BuildServiceProvider();
        var oidcOptions = provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("oidc");
        using var scope = provider.CreateScope();
        var events = Assert.IsType<TokenHandlerOpenIdConnectEvents>(scope.ServiceProvider.GetRequiredService(oidcOptions.EventsType!));
        var httpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var context = new RemoteFailureContext(httpContext,
            new AuthenticationScheme("oidc", "oidc", typeof(OpenIdConnectHandler)),
            oidcOptions, new AuthenticationFailureException("Correlation failed."));

        await events.RemoteFailure(context);

        Assert.True(context.Result?.Handled);
        Assert.Equal(expectedStatus, context.Response.StatusCode);
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        Assert.Equal(redirectUri ?? string.Empty, context.Response.Headers.Location.ToString());
    }

    [Fact]
    public async Task OnRemoteFailure_LeavesOtherFailuresUnhandled()
    {
        var services = new ServiceCollection();
        RegisterTokenHandler(services, options => options.LoginFailureRedirectUri = "/login-error");
        using var provider = services.BuildServiceProvider();
        var oidcOptions = provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("oidc");
        using var scope = provider.CreateScope();
        var events = Assert.IsType<TokenHandlerOpenIdConnectEvents>(scope.ServiceProvider.GetRequiredService(oidcOptions.EventsType!));
        var httpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var context = new RemoteFailureContext(httpContext,
            new AuthenticationScheme("oidc", "oidc", typeof(OpenIdConnectHandler)),
            oidcOptions, new AuthenticationFailureException("Token validation failed."));

        await events.RemoteFailure(context);

        Assert.Null(context.Result);
        Assert.False(context.Response.Headers.ContainsKey("Location"));
    }

    [Fact]
    public async Task OnRedirectToIdentityProvider_ForwardsOnlyApprovedProperties()
    {
        var services = new ServiceCollection();
        RegisterTokenHandler(services, options => options.AllowedOidcParameters = ["acr_values", "prompt"]);
        using var provider = services.BuildServiceProvider();
        var oidcOptions = provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("oidc");
        using var scope = provider.CreateScope();
        var events = Assert.IsType<TokenHandlerOpenIdConnectEvents>(scope.ServiceProvider.GetRequiredService(oidcOptions.EventsType!));
        var properties = new AuthenticationProperties();
        properties.SetParameter("acr_values", "mfa");
        properties.SetParameter("prompt", " ");
        properties.SetParameter("state", "spoof");
        properties.SetParameter("unused", "ignored");
        var context = new RedirectContext(
            new DefaultHttpContext { RequestServices = scope.ServiceProvider },
            new AuthenticationScheme("oidc", "oidc", typeof(OpenIdConnectHandler)),
            oidcOptions, properties)
        {
            ProtocolMessage = new OpenIdConnectMessage { State = "protected", Prompt = "login" }
        };

        await events.RedirectToIdentityProvider(context);

        Assert.Equal("mfa", context.ProtocolMessage.GetParameter("acr_values"));
        Assert.Equal("protected", context.ProtocolMessage.State);
        Assert.Equal("login", context.ProtocolMessage.Prompt);
        Assert.Null(context.ProtocolMessage.GetParameter("unused"));
    }

    [Fact]
    public async Task OnRedirectToIdentityProvider_WithNullAllowList_PreservesHostParameters()
    {
        var services = new ServiceCollection();
        RegisterTokenHandler(services, options => options.AllowedOidcParameters = null!);
        using var provider = services.BuildServiceProvider();
        var oidcOptions = provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("oidc");
        using var scope = provider.CreateScope();
        var events = Assert.IsType<TokenHandlerOpenIdConnectEvents>(scope.ServiceProvider.GetRequiredService(oidcOptions.EventsType!));
        var properties = new AuthenticationProperties();
        properties.SetParameter("prompt", "none");
        var context = new RedirectContext(new DefaultHttpContext(),
            new AuthenticationScheme("oidc", "oidc", typeof(OpenIdConnectHandler)), oidcOptions, properties)
        {
            ProtocolMessage = new OpenIdConnectMessage { Prompt = "login" }
        };

        await events.RedirectToIdentityProvider(context);

        Assert.Equal("login", context.ProtocolMessage.Prompt);
    }

    [Fact]
    public async Task OnRedirectToIdentityProviderForSignOut_SetsIdTokenHintFromTheParameter_AndReplacesTheHostHandler()
    {
        var configuredEventInvoked = false;
        var services = new ServiceCollection();
        RegisterTokenHandler(
            services,
            configureOidcOptions: oidcOptions => oidcOptions.Events = new OpenIdConnectEvents
            {
                OnRedirectToIdentityProviderForSignOut = _ =>
                {
                    configuredEventInvoked = true;
                    return Task.CompletedTask;
                }
            });
        using var serviceProvider = services.BuildServiceProvider();
        var oidcOptions = serviceProvider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("oidc");
        using var scope = serviceProvider.CreateScope();
        var events = Assert.IsType<TokenHandlerOpenIdConnectEvents>(scope.ServiceProvider.GetRequiredService(oidcOptions.EventsType!));
        var properties = new AuthenticationProperties();
        properties.SetParameter(LogoutEndpoint.IdTokenHintParameter, "stored-id-token");
        var context = new RedirectContext(
            new DefaultHttpContext { RequestServices = scope.ServiceProvider },
            new AuthenticationScheme("oidc", "oidc", typeof(OpenIdConnectHandler)),
            oidcOptions,
            properties)
        {
            ProtocolMessage = new OpenIdConnectMessage()
        };

        await events.RedirectToIdentityProviderForSignOut(context);

        Assert.Equal("stored-id-token", context.ProtocolMessage.IdTokenHint);
        Assert.False(configuredEventInvoked);
        Assert.DoesNotContain(LogoutEndpoint.IdTokenHintParameter, properties.Items.Keys);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData(null, true)]
    public async Task OnRedirectToIdentityProviderForSignOut_WithoutTheParameter_LeavesIdTokenHintAlone(string? idToken, bool missingProperties)
    {
        var services = new ServiceCollection();
        RegisterTokenHandler(services);
        using var serviceProvider = services.BuildServiceProvider();
        var oidcOptions = serviceProvider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("oidc");
        using var scope = serviceProvider.CreateScope();
        var events = Assert.IsType<TokenHandlerOpenIdConnectEvents>(scope.ServiceProvider.GetRequiredService(oidcOptions.EventsType!));
        var properties = new AuthenticationProperties();
        properties.SetParameter(LogoutEndpoint.IdTokenHintParameter, idToken);
        var context = new RedirectContext(
            new DefaultHttpContext { RequestServices = scope.ServiceProvider },
            new AuthenticationScheme("oidc", "oidc", typeof(OpenIdConnectHandler)),
            oidcOptions,
            missingProperties ? null! : properties)
        {
            ProtocolMessage = new OpenIdConnectMessage { IdTokenHint = "host-id-token" }
        };

        await events.RedirectToIdentityProviderForSignOut(context);

        Assert.NotNull(context.Properties);
        Assert.Equal("host-id-token", context.ProtocolMessage.IdTokenHint);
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

        Assert.Equal("host-id-token", context.ProtocolMessage.IdTokenHint);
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
