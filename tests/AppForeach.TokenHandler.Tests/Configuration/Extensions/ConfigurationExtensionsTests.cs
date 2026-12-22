using AppForeach.TokenHandler.Authentication;
using AppForeach.TokenHandler.Caching;
using AppForeach.TokenHandler.Configuration.Extensions;
using AppForeach.TokenHandler.Configuration.Options;
using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Tests.Common;
using AppForeach.TokenHandler.Tokens;
using AppForeach.TokenHandler.Tokens.Refresh;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Medallion.Threading;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Moq;
using System.Security.Claims;
using ConfigurationExtensions = AppForeach.TokenHandler.Configuration.Extensions.ConfigurationExtensions;

using static AppForeach.TokenHandler.Sessions.Extensions.SessionExtensions;

namespace AppForeach.TokenHandler.Tests.Configuration.Extensions;

public class ConfigurationExtensionsTests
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
    [InlineData(false, "preferred_username", "roles", true)]
    [InlineData(true, "email", "custom_roles", false)]
    public void AddTokenHandler_ConfiguresClaimMapping(bool overrideDefaults, string name, string role, bool mapInboundClaims)
    {
        var services = new ServiceCollection();
        RegisterTokenHandler(services, configureOidcOptions: options =>
        {
            if (overrideDefaults)
            {
                options.TokenValidationParameters.NameClaimType = name;
                options.TokenValidationParameters.RoleClaimType = role;
                options.MapInboundClaims = mapInboundClaims;
            }
        });
        using var provider = services.BuildServiceProvider();
        var oidc = provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("oidc");
        Assert.Equal(name, oidc.TokenValidationParameters.NameClaimType);
        Assert.Equal(role, oidc.TokenValidationParameters.RoleClaimType);
        Assert.Equal(mapInboundClaims, oidc.MapInboundClaims);
    }

    [Fact]
    public async Task AddTokenHandler_RegistersOnlyCookieAndOidcSchemes()
    {
        var services = new ServiceCollection();
        RegisterTokenHandler(services);
        using var provider = services.BuildServiceProvider();
        var schemes = await provider.GetRequiredService<IAuthenticationSchemeProvider>().GetAllSchemesAsync();
        Assert.Equal(new[] { "Cookies", "oidc" }, schemes.Select(scheme => scheme.Name).Order().ToArray());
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
    public void AddTokenHandler_RequestsAdditionalScopesAtLogin()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        RegisterTokenHandler(services, configureOidcOptions: options =>
        {
            options.Scope.Add("api-audience");
            options.Scope.Add("internalapi-audience");
        });

        // Assert
        var oidcOptions = services.BuildServiceProvider()
            .GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>()
            .Get("oidc");
        Assert.Contains("openid", oidcOptions.Scope);
        Assert.Contains("profile", oidcOptions.Scope);
        Assert.Contains("api-audience", oidcOptions.Scope);
        Assert.Contains("internalapi-audience", oidcOptions.Scope);
    }

    [Fact]
    public void AddTokenHandler_ThrowsWhenRequiredOidcOptionsAreMissing()
    {
        var services = new ServiceCollection();
        services.AddTokenHandler(
            options => options.CacheOptions.RedisConnectionString = "redis.example:6379");
        using var serviceProvider = services.BuildServiceProvider();

        var exception = Assert.Throws<OptionsValidationException>(
            () => serviceProvider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value);

        Assert.Contains("ConfigureOidcOptions.Authority", exception.Message);
        Assert.Contains("ConfigureOidcOptions.ClientId", exception.Message);
        Assert.Contains("ConfigureOidcOptions.ClientSecret", exception.Message);
        Assert.Throws<OptionsValidationException>(() => serviceProvider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("oidc"));
    }

    [Fact]
    public void AddTokenHandler_WithHostSuppliedOptionsAndNoCallback_PreservesOidcConfiguration()
    {
        var services = new ServiceCollection();
        services.AddSingleton(TestRedisConnection.Create());
        var hostOptions = new TokenHandlerOptions { CacheOptions = { RedisConnectionString = "redis.example:6379" } };
        services.AddSingleton<IOptions<TokenHandlerOptions>>(Microsoft.Extensions.Options.Options.Create(hostOptions));
        services.Configure<OpenIdConnectOptions>("oidc", options =>
        {
            options.Authority = "https://idp.example/realms/host";
            options.ClientId = "host-client";
            options.ClientSecret = "host-secret";
        });
        services.AddTokenHandler(options => options.CacheOptions.RedisConnectionString = hostOptions.CacheOptions.RedisConnectionString);
        using var provider = services.BuildServiceProvider();

        var oidcOptions = provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("oidc");

        Assert.Equal("https://idp.example/realms/host", oidcOptions.Authority);
        Assert.Equal("host-client", oidcOptions.ClientId);
        Assert.Equal("host-secret", oidcOptions.ClientSecret);
        Assert.Equal(typeof(TokenHandlerOpenIdConnectEvents), oidcOptions.EventsType);
    }

    [Fact]
    public void AddTokenHandler_ThrowsWhenConfigurationCallbackIsNull()
    {
        var services = new ServiceCollection();

        Assert.Throws<ArgumentNullException>(() => services.AddTokenHandler(null!));
    }

    [Fact]
    public void AddTokenHandler_WithCustomOptions_ConfiguresOptions()
    {
        // Arrange
        var services = new ServiceCollection();
        var expectedAuthority = "https://custom.authority.com";
        var expectedClientId = "custom-client-id";
        var expectedClientSecret = "custom-secret";
        var configureCalls = 0;
        var customEvents = new OpenIdConnectEvents
        {
            OnRemoteFailure = _ => Task.CompletedTask
        };

        // Act
        var result = RegisterTokenHandler(
            services,
            options =>
            {
                options.CacheOptions.RedisConnectionString = "redis.example:6379";
            },
            oidcOptions =>
            {
                configureCalls++;
                oidcOptions.Authority = expectedAuthority;
                oidcOptions.ClientId = expectedClientId;
                oidcOptions.ClientSecret = expectedClientSecret;
                oidcOptions.CallbackPath = "/gateway/signin-oidc";
                oidcOptions.SignedOutCallbackPath = "/gateway/signout-callback-oidc";
                oidcOptions.RequireHttpsMetadata = false;
                oidcOptions.Events = customEvents;
            });

        // Assert
        Assert.Same(services, result);
        var serviceProvider = services.BuildServiceProvider();

        var configuredOptions = serviceProvider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("oidc");
        Assert.Equal(expectedAuthority, configuredOptions.Authority);
        Assert.Equal(expectedClientId, configuredOptions.ClientId);
        Assert.Equal(expectedClientSecret, configuredOptions.ClientSecret);
        Assert.Equal("/gateway/signin-oidc", configuredOptions.CallbackPath);
        Assert.Equal("/gateway/signout-callback-oidc", configuredOptions.SignedOutCallbackPath);
        Assert.False(configuredOptions.RequireHttpsMetadata);
        Assert.Equal(typeof(TokenHandlerOpenIdConnectEvents), configuredOptions.EventsType);
        using var scope = serviceProvider.CreateScope();
        Assert.IsType<TokenHandlerOpenIdConnectEvents>(scope.ServiceProvider.GetRequiredService(configuredOptions.EventsType!));

        var infrastructureOptions = serviceProvider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value;
        Assert.Equal("redis.example:6379", infrastructureOptions.CacheOptions.RedisConnectionString);
        Assert.Equal(
            "redis.example:6379",
            serviceProvider.GetRequiredService<IOptions<Microsoft.Extensions.Caching.StackExchangeRedis.RedisCacheOptions>>().Value.Configuration);
        Assert.Equal(2, configureCalls); // Once during TokenHandlerOptions validation and once for the named OIDC options.
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AddExpiringTokensRefreshInfrastructure_ThrowsWhenOptionsAreResolvedWithoutRedisConnectionString(string? connectionString)
    {
        var services = new ServiceCollection();
        services.AddExpiringTokensRefreshInfrastructure(
            options =>
            {
                options.CacheOptions.RedisConnectionString = connectionString!;
                options.ConfigureOidcOptions = oidcOptions =>
                {
                    oidcOptions.Authority = "https://idp.example/realms/test";
                    oidcOptions.ClientId = "refresh-worker";
                    oidcOptions.ClientSecret = "test-secret";
                };
            });
        using var serviceProvider = services.BuildServiceProvider();

        var exception = Assert.Throws<OptionsValidationException>(
            () => serviceProvider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value);

        Assert.Contains("Redis:ConnectionString", exception.Message);
    }

    [Fact]
    public void AddExpiringTokensRefreshInfrastructure_UsesConfiguredRedisConnectionString()
    {
        var services = new ServiceCollection();
        services.AddExpiringTokensRefreshInfrastructure(
            options =>
            {
                options.CacheOptions.RedisConnectionString = "redis.example:6379";
                options.ConfigureOidcOptions = oidcOptions =>
                {
                    oidcOptions.Authority = "https://idp.example/realms/test";
                    oidcOptions.ClientId = "refresh-worker";
                    oidcOptions.ClientSecret = "test-secret";
                };
            });

        using var serviceProvider = services.BuildServiceProvider();
        var redisOptions = serviceProvider
            .GetRequiredService<IOptions<Microsoft.Extensions.Caching.StackExchangeRedis.RedisCacheOptions>>()
            .Value;

        Assert.Equal("redis.example:6379", redisOptions.Configuration);
    }

    [Fact]
    public void AddTokenHandler_RegistersSharedDistributedCacheAndLockProvider()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        RegisterTokenHandler(services);

        // Assert
        var serviceProvider = services.BuildServiceProvider();
        Assert.NotNull(serviceProvider.GetService<IDistributedCache>());
        Assert.NotNull(serviceProvider.GetService<IDistributedLockProvider>());
        Assert.IsType<CacheService>(serviceProvider.GetService<ICacheService>());
        Assert.Equal(ServiceLifetime.Singleton, services.Single(descriptor => descriptor.ServiceType == typeof(ICacheService)).Lifetime);
    }

    [Fact]
    public void AddTokenHandler_RegistersHttpContextAccessor()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        RegisterTokenHandler(services);

        // Assert
        var serviceProvider = services.BuildServiceProvider();
        var httpContextAccessor = serviceProvider.GetService<IHttpContextAccessor>();
        Assert.NotNull(httpContextAccessor);
    }

    [Fact]
    public void AddTokenHandler_RegistersHttpClient()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        RegisterTokenHandler(services);

        // Assert
        var serviceProvider = services.BuildServiceProvider();
        var httpClientFactory = serviceProvider.GetService<IHttpClientFactory>();
        Assert.NotNull(httpClientFactory);
        var client = httpClientFactory.CreateClient(ConfigurationExtensions.TokenHandlerHttpClientName);
        Assert.NotNull(client);
    }

    [Fact]
    public void AddTokenHandler_RegistersTokenLifecycleServices()
    {
        var services = new ServiceCollection();

        RegisterTokenHandler(services);

        var serviceProvider = services.BuildServiceProvider();
        Assert.NotNull(serviceProvider.GetService<ITokenStorageService>());
        Assert.NotNull(serviceProvider.GetService<ICacheService>());
        Assert.NotNull(serviceProvider.GetService<ITicketStorageService>());
        Assert.NotNull(serviceProvider.GetService<ISessionService>());
        Assert.IsType<SessionLockService>(serviceProvider.GetService<ISessionLockService>());
        Assert.IsType<TokenService>(serviceProvider.GetService<ITokenService>());
        Assert.NotNull(serviceProvider.GetService<AppForeach.TokenHandler.Tokens.Refresh.IBackgroundTokenRefreshService>());
    }

    [Fact]
    public void AddTokenHandler_PreservesRegisteredSessionLockService()
    {
        var services = new ServiceCollection();
        var sessionLocks = Mock.Of<ISessionLockService>();
        services.AddSingleton(sessionLocks);
        RegisterTokenHandler(services);

        using var serviceProvider = services.BuildServiceProvider();

        Assert.Same(sessionLocks, serviceProvider.GetRequiredService<ISessionLockService>());
    }

    [Fact]
    public void AddTokenHandler_DoesNotSaveTokensInTheAuthCookie()
    {
        var services = new ServiceCollection();
        RegisterTokenHandler(services);

        using var serviceProvider = services.BuildServiceProvider();
        var oidcOptions = serviceProvider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("oidc");

        Assert.False(oidcOptions.SaveTokens);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddTokenHandler_RestoresMissingDefaultScopes(bool includeOpenId)
    {
        var services = new ServiceCollection();
        services.Configure<OpenIdConnectOptions>("oidc", options =>
        {
            options.Scope.Clear();
            if (includeOpenId)
                options.Scope.Add("openid");
            options.Scope.Add("custom");
        });
        RegisterTokenHandler(services);
        using var provider = services.BuildServiceProvider();

        var oidcOptions = provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("oidc");

        Assert.Equal(new[] { "custom", "openid", "profile" }, oidcOptions.Scope.Order());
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
        properties.SetParameter(LogoutService.IdTokenHintParameter, "stored-id-token");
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
        Assert.DoesNotContain(LogoutService.IdTokenHintParameter, properties.Items.Keys);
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
        properties.SetParameter(LogoutService.IdTokenHintParameter, idToken);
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

    [Fact]
    public void AddTokenHandler_RegistersTokenServiceForRevocation()
    {
        var services = new ServiceCollection();

        RegisterTokenHandler(services);

        Assert.IsType<TokenService>(services.BuildServiceProvider().GetService<ITokenService>());
    }

    [Fact]
    public void AddExpiringTokensRefreshInfrastructure_RegistersScheduledRefreshWithoutRevocation()
    {
        var services = new ServiceCollection();
        services.AddSingleton(TestRedisConnection.Create());

        services.AddExpiringTokensRefreshInfrastructure(options =>
        {
            options.ConfigureOidcOptions = oidcOptions =>
            {
                oidcOptions.Authority = "https://idp.example/realms/test";
                oidcOptions.ClientId = "refresh-worker";
                oidcOptions.ClientSecret = "test-secret";
            };
            options.CacheOptions.RedisConnectionString = "redis.example:6379";
        });

        using var provider = services.BuildServiceProvider();
        Assert.IsType<TokenService>(provider.GetService<ITokenService>());
        Assert.NotNull(provider.GetService<AppForeach.TokenHandler.Tokens.Refresh.IBackgroundTokenRefreshService>());
    }

    [Fact]
    public void AddTokenHandler_RegistersAuthentication()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        RegisterTokenHandler(services);

        // Assert
        var serviceProvider = services.BuildServiceProvider();
        var authenticationSchemeProvider = serviceProvider.GetService<IAuthenticationSchemeProvider>();
        Assert.NotNull(authenticationSchemeProvider);
    }

    [Fact]
    public async Task AddTokenHandler_UsesCookieAsDefaultChallengeAndEnablesSlidingExpiration()
    {
        var services = new ServiceCollection();
        RegisterTokenHandler(services);
        using var serviceProvider = services.BuildServiceProvider();

        var schemes = serviceProvider.GetRequiredService<IAuthenticationSchemeProvider>();
        var cookieOptions = serviceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get("Cookies");

        Assert.Equal("Cookies", serviceProvider.GetRequiredService<IOptions<AuthenticationOptions>>().Value.DefaultScheme);
        Assert.Equal("oidc", (await schemes.GetDefaultChallengeSchemeAsync())?.Name);
        Assert.True(cookieOptions.SlidingExpiration);
        Assert.True(cookieOptions.Cookie.HttpOnly);
        Assert.Equal(CookieSecurePolicy.Always, cookieOptions.Cookie.SecurePolicy);
        Assert.Equal(SameSiteMode.Lax, cookieOptions.Cookie.SameSite);
        Assert.Equal("session-id", cookieOptions.Cookie.Name);
        Assert.Equal(TimeSpan.FromDays(14), cookieOptions.Cookie.MaxAge);
        Assert.Equal(TimeSpan.FromDays(14), cookieOptions.ExpireTimeSpan);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddTokenHandler_AppliesCookieOptionsAfterLibraryDefaults(bool explicitMaxAge)
    {
        var services = new ServiceCollection();
        RegisterTokenHandler(services, options =>
        {
            options.CookieOptions.SlidingExpiration = false;
            options.CookieOptions.Cookie.HttpOnly = false;
            options.CookieOptions.Cookie.SecurePolicy = CookieSecurePolicy.None;
            options.CookieOptions.Cookie.SameSite = SameSiteMode.Strict;
            options.CookieOptions.ExpireTimeSpan = TimeSpan.FromHours(2);
            if (explicitMaxAge)
                options.CookieOptions.Cookie.MaxAge = TimeSpan.FromMinutes(30);
        });
        using var serviceProvider = services.BuildServiceProvider();

        var cookieOptions = serviceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get("Cookies");

        Assert.False(cookieOptions.SlidingExpiration);
        Assert.False(cookieOptions.Cookie.HttpOnly);
        Assert.Equal(CookieSecurePolicy.None, cookieOptions.Cookie.SecurePolicy);
        Assert.Equal(SameSiteMode.Strict, cookieOptions.Cookie.SameSite);
        Assert.Equal(TimeSpan.FromHours(2), cookieOptions.ExpireTimeSpan);
        Assert.Equal(explicitMaxAge ? TimeSpan.FromMinutes(30) : TimeSpan.FromHours(2), cookieOptions.Cookie.MaxAge);
    }

    [Fact]
    public void AddTokenHandler_DoesNotRegisterMvc()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        RegisterTokenHandler(services);

        // Assert: UseTokenHandler maps the token handler endpoints with minimal APIs instead.
        Assert.DoesNotContain(services, s => s.ServiceType == typeof(Microsoft.AspNetCore.Mvc.ApplicationParts.ApplicationPartManager));
        Assert.DoesNotContain(services, s => s.ServiceType == typeof(Microsoft.Extensions.Options.IConfigureOptions<Microsoft.AspNetCore.Mvc.MvcOptions>));
    }

    [Fact]
    public void AddTokenHandler_RegistersAuthorization()
    {
        var services = new ServiceCollection();

        RegisterTokenHandler(services);

        // WebApplication adds UseAuthorization only when this service is registered.
        Assert.Contains(services, s => s.ServiceType == typeof(Microsoft.AspNetCore.Authorization.IAuthorizationHandlerProvider));
        Assert.Contains(services, s => s.ServiceType == typeof(Microsoft.AspNetCore.Authorization.Policy.IPolicyEvaluator));
    }

    [Fact]
    public void UseTokenHandler_ReturnsTheAppAndMapsTheEndpoints()
    {
        // Arrange
        var builder = WebApplication.CreateSlimBuilder();
        RegisterTokenHandler(builder.Services);
        using var app = builder.Build();

        // Act
        var result = app.UseTokenHandler();

        // Assert
        Assert.Same(app, result);
        var names = ((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .Select(endpoint => endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IEndpointNameMetadata>()?.EndpointName)
            .OfType<string>()
            .ToList();
        Assert.Equal(
            ["TokenHandler.login", "TokenHandler.logout", "TokenHandler.userinfo"],
            names);
    }

    [Fact]
    public void AddTokenHandler_RegistersDistributedMemoryCache()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        RegisterTokenHandler(services);

        // Assert
        Assert.Contains(services, s => s.ServiceType == typeof(Microsoft.Extensions.Caching.Distributed.IDistributedCache));
    }

    [Fact]
    public void AddExpiringTokensRefreshInfrastructure_ConfiguresRefreshThreshold()
    {
        var services = new ServiceCollection();

        services.AddExpiringTokensRefreshInfrastructure(options =>
        {
            options.ConfigureOidcOptions = oidcOptions =>
            {
                oidcOptions.Authority = "https://idp.example/realms/test";
                oidcOptions.ClientId = "refresh-worker";
                oidcOptions.ClientSecret = "test-secret";
            };
            options.AccessTokenOptions.RefreshBeforeExpirationInMinutes = TimeSpan.FromMinutes(2);
            options.CacheOptions.RedisConnectionString = "redis.example:6379";
        });

        var serviceProvider = services.BuildServiceProvider();
        var configuredOptions = serviceProvider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value;

        Assert.Equal(TimeSpan.FromMinutes(2), configuredOptions.AccessTokenOptions.RefreshBeforeExpirationInMinutes);
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(IHostedService));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    [InlineData(true)]
    public void AddTokenHandler_RegistersRefreshSchedulerOnlyWhenEnabled(bool? enabled)
    {
        var services = new ServiceCollection();
        RegisterTokenHandler(services, options =>
        {
            if (enabled.HasValue)
            {
                options.BackgroundRefreshOptions.Enabled = enabled.Value;
            }
        });

        var schedulers = services.Where(descriptor => descriptor.ServiceType == typeof(IHostedService)
            && descriptor.ImplementationType == typeof(BackgroundTokenRefreshHostedService));
        Assert.Equal(enabled == true ? 1 : 0, schedulers.Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddTokenHandler_BindsSampleRefreshSettingsAndEnvironmentOverride(bool overrideSettings)
    {
        const string prefix = "TokenHandlerRefreshTest_";
        string enabledKey = prefix + "TokenHandler__BackgroundRefreshOptions__Enabled";
        string intervalKey = prefix + "TokenHandler__BackgroundRefreshOptions__PollingIntervalInMinutes";
        string windowKey = prefix + "TokenHandler__AccessTokenOptions__RefreshBeforeExpirationInMinutes";
        try
        {
            if (overrideSettings)
            {
                Environment.SetEnvironmentVariable(enabledKey, "false");
                Environment.SetEnvironmentVariable(intervalKey, "00:00:30");
                Environment.SetEnvironmentVariable(windowKey, "00:08:00");
            }

            var configuration = new ConfigurationBuilder().AddEnvironmentVariables(prefix).Build();
            var services = new ServiceCollection();
            RegisterTokenHandler(services, options =>
            {
                options.BackgroundRefreshOptions.Enabled = true;
                configuration.GetSection("TokenHandler:BackgroundRefreshOptions").Bind(options.BackgroundRefreshOptions);
                configuration.GetSection("TokenHandler:AccessTokenOptions").Bind(options.AccessTokenOptions);
            });
            using var provider = services.BuildServiceProvider();
            var configured = provider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value;

            Assert.Equal(!overrideSettings, configured.BackgroundRefreshOptions.Enabled);
            Assert.Equal(overrideSettings ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(1), configured.BackgroundRefreshOptions.PollingIntervalInMinutes);
            Assert.Equal(TimeSpan.FromMinutes(overrideSettings ? 8 : 5), configured.AccessTokenOptions.RefreshBeforeExpirationInMinutes);
            Assert.Equal(overrideSettings ? 0 : 1, services.Count(descriptor => descriptor.ImplementationType == typeof(BackgroundTokenRefreshHostedService)));
        }
        finally
        {
            Environment.SetEnvironmentVariable(enabledKey, null);
            Environment.SetEnvironmentVariable(intervalKey, null);
            Environment.SetEnvironmentVariable(windowKey, null);
        }
    }

    [Fact]
    public async Task HostedRefresh_UsesRegisteredSessionStorageAndTokenService()
    {
        var storedToken = new OpenIdConnectMessage { AccessToken = "old-token" };
        var refreshedToken = new OpenIdConnectMessage { AccessToken = "new-token" };
        var stored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var storage = new Mock<ITokenStorageService>();
        storage.Setup(service => service.GetSessionIdsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new[] { "session" });
        storage.Setup(service => service.GetAsync("session", It.IsAny<CancellationToken>())).ReturnsAsync(storedToken);
        storage.Setup(service => service.StoreAsync("session", refreshedToken, It.IsAny<CancellationToken>()))
            .Callback(() => stored.TrySetResult()).Returns(Task.CompletedTask);
        var tokens = new Mock<ITokenService>();
        tokens.Setup(service => service.ShouldRefresh(storedToken)).Returns(true);
        tokens.Setup(service => service.RefreshAsync(storedToken, It.IsAny<CancellationToken>())).ReturnsAsync(refreshedToken);
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(storage.Object);
        builder.Services.AddSingleton(tokens.Object);
        builder.Services.AddSingleton<IDistributedLockProvider>(new TestLockProvider());
        RegisterTokenHandler(builder.Services, options => options.BackgroundRefreshOptions.Enabled = true);
        using var host = builder.Build();

        Assert.Same(tokens.Object, host.Services.GetRequiredService<ITokenService>());
        Assert.Same(storage.Object, host.Services.GetRequiredService<ITokenStorageService>());
        Assert.IsType<BackgroundTokenRefreshService>(host.Services.GetRequiredService<IBackgroundTokenRefreshService>());

        await host.StartAsync();
        try
        {
            await stored.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await host.StopAsync();
        }
        storage.Verify(service => service.StoreAsync("session", refreshedToken, It.IsAny<CancellationToken>()), Times.Once);
    }

    private static IServiceCollection RegisterTokenHandler(
        IServiceCollection services,
        Action<TokenHandlerOptions>? configureOptions = null,
        Action<OpenIdConnectOptions>? configureOidcOptions = null,
        Action<TokenHandlerOptions>? configureCookieOptions = null)
    {
        services.AddSingleton(TestRedisConnection.Create());
        return services.AddTokenHandler(options =>
        {
            options.CacheOptions.RedisConnectionString = "redis.example:6379";
            options.ConfigureOidcOptions = oidcOptions =>
            {
                oidcOptions.Authority = "https://idp.example/realms/test";
                oidcOptions.ClientId = "test-client";
                oidcOptions.ClientSecret = "test-secret";
                configureOidcOptions?.Invoke(oidcOptions);
            };
            configureOptions?.Invoke(options);
            configureCookieOptions?.Invoke(options);
        });
    }
}
