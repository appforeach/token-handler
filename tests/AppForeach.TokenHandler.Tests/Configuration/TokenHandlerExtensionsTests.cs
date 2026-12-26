using AppForeach.TokenHandler.Authentication;
using AppForeach.TokenHandler.Caching;
using AppForeach.TokenHandler.Configuration;
using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Tests.Common;
using AppForeach.TokenHandler.Keycloak;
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

using static AppForeach.TokenHandler.Tests.Common.TestTokenHandlerRegistration;

namespace AppForeach.TokenHandler.Tests.Configuration;

public class TokenHandlerExtensionsTests
{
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
        oidc.TokenValidationParameters.NameClaimType.ShouldBe(name);
        oidc.TokenValidationParameters.RoleClaimType.ShouldBe(role);
        oidc.MapInboundClaims.ShouldBe(mapInboundClaims);
    }

    [Fact]
    public async Task AddTokenHandler_RegistersOnlyCookieAndOidcSchemes()
    {
        var services = new ServiceCollection();
        RegisterTokenHandler(services);
        using var provider = services.BuildServiceProvider();
        var schemes = await provider.GetRequiredService<IAuthenticationSchemeProvider>().GetAllSchemesAsync();
        schemes.Select(scheme => scheme.Name).Order().ToArray().ShouldBe(new[] { "Cookies", "oidc" });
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
        oidcOptions.Scope.ShouldContain("openid");
        oidcOptions.Scope.ShouldContain("profile");
        oidcOptions.Scope.ShouldContain("api-audience");
        oidcOptions.Scope.ShouldContain("internalapi-audience");
    }

    [Fact]
    public void AddTokenHandler_ThrowsWhenRequiredOidcOptionsAreMissing()
    {
        var services = new ServiceCollection();
        services.AddTokenHandler(
            options => options.CacheOptions.RedisConnectionString = "redis.example:6379");
        using var serviceProvider = services.BuildServiceProvider();

        var exception = Should.Throw<OptionsValidationException>(
            () => serviceProvider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value).ShouldBeOfType<OptionsValidationException>();

        exception.Message.ShouldContain("ConfigureOidcOptions.Authority", Case.Sensitive);
        exception.Message.ShouldContain("ConfigureOidcOptions.ClientId", Case.Sensitive);
        exception.Message.ShouldContain("ConfigureOidcOptions.ClientSecret", Case.Sensitive);
        Should.Throw<OptionsValidationException>(() => serviceProvider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("oidc")).ShouldBeOfType<OptionsValidationException>();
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

        oidcOptions.Authority.ShouldBe("https://idp.example/realms/host");
        oidcOptions.ClientId.ShouldBe("host-client");
        oidcOptions.ClientSecret.ShouldBe("host-secret");
        oidcOptions.EventsType.ShouldBe(typeof(TokenHandlerOpenIdConnectEvents));
    }

    [Fact]
    public void AddTokenHandler_ThrowsWhenConfigurationCallbackIsNull()
    {
        var services = new ServiceCollection();

        Should.Throw<ArgumentNullException>(() => services.AddTokenHandler(null!)).ShouldBeOfType<ArgumentNullException>();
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
        result.ShouldBeSameAs(services);
        var serviceProvider = services.BuildServiceProvider();

        var configuredOptions = serviceProvider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("oidc");
        configuredOptions.Authority.ShouldBe(expectedAuthority);
        configuredOptions.ClientId.ShouldBe(expectedClientId);
        configuredOptions.ClientSecret.ShouldBe(expectedClientSecret);
        configuredOptions.CallbackPath.ShouldBe(new PathString("/gateway/signin-oidc"));
        configuredOptions.SignedOutCallbackPath.ShouldBe(new PathString("/gateway/signout-callback-oidc"));
        configuredOptions.RequireHttpsMetadata.ShouldBeFalse();
        configuredOptions.EventsType.ShouldBe(typeof(TokenHandlerOpenIdConnectEvents));
        using var scope = serviceProvider.CreateScope();
        scope.ServiceProvider.GetRequiredService(configuredOptions.EventsType!).ShouldBeOfType<TokenHandlerOpenIdConnectEvents>();

        var infrastructureOptions = serviceProvider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value;
        infrastructureOptions.CacheOptions.RedisConnectionString.ShouldBe("redis.example:6379");
        serviceProvider.GetRequiredService<IOptions<Microsoft.Extensions.Caching.StackExchangeRedis.RedisCacheOptions>>().Value.Configuration.ShouldBe("redis.example:6379");
        configureCalls.ShouldBe(2); // Once during TokenHandlerOptions validation and once for the named OIDC options.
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

        var exception = Should.Throw<OptionsValidationException>(
            () => serviceProvider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value).ShouldBeOfType<OptionsValidationException>();

        exception.Message.ShouldContain("Redis:ConnectionString", Case.Sensitive);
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

        redisOptions.Configuration.ShouldBe("redis.example:6379");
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
        serviceProvider.GetService<IDistributedCache>().ShouldNotBeNull();
        serviceProvider.GetService<IDistributedLockProvider>().ShouldNotBeNull();
        serviceProvider.GetService<ICacheService>().ShouldBeOfType<CacheService>();
        services.Single(descriptor => descriptor.ServiceType == typeof(ICacheService)).Lifetime.ShouldBe(ServiceLifetime.Singleton);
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
        httpContextAccessor.ShouldNotBeNull();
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
        httpClientFactory.ShouldNotBeNull();
        var client = httpClientFactory.CreateClient(TokenHandlerExtensions.TokenHandlerHttpClientName);
        client.ShouldNotBeNull();
    }

    [Fact]
    public void AddTokenHandler_RegistersTokenLifecycleServices()
    {
        var services = new ServiceCollection();

        RegisterTokenHandler(services);

        var serviceProvider = services.BuildServiceProvider();
        serviceProvider.GetService<ITokenStorageService>().ShouldNotBeNull();
        serviceProvider.GetService<ICacheService>().ShouldNotBeNull();
        serviceProvider.GetService<ITicketStorageService>().ShouldNotBeNull();
        serviceProvider.GetService<ISessionService>().ShouldNotBeNull();
        serviceProvider.GetService<ISessionLockService>().ShouldBeOfType<SessionLockService>();
        serviceProvider.GetService<ITokenService>().ShouldBeOfType<TokenService>();
        serviceProvider.GetService<AppForeach.TokenHandler.Tokens.Refresh.IBackgroundTokenRefreshService>().ShouldNotBeNull();
    }

    [Fact]
    public void AddTokenHandler_PreservesRegisteredSessionLockService()
    {
        var services = new ServiceCollection();
        var sessionLocks = Mock.Of<ISessionLockService>();
        services.AddSingleton(sessionLocks);
        RegisterTokenHandler(services);

        using var serviceProvider = services.BuildServiceProvider();

        serviceProvider.GetRequiredService<ISessionLockService>().ShouldBeSameAs(sessionLocks);
    }

    [Fact]
    public void AddTokenHandler_DoesNotSaveTokensInTheAuthCookie()
    {
        var services = new ServiceCollection();
        RegisterTokenHandler(services);

        using var serviceProvider = services.BuildServiceProvider();
        var oidcOptions = serviceProvider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("oidc");

        oidcOptions.SaveTokens.ShouldBeFalse();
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

        oidcOptions.Scope.Order().ShouldBe(new[] { "custom", "openid", "profile" });
    }

    [Fact]
    public void AddTokenHandler_RegistersTokenServiceForRevocation()
    {
        var services = new ServiceCollection();

        RegisterTokenHandler(services);

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IKeycloakClient>().ShouldBeOfType<KeycloakClient>();
        provider.GetRequiredService<ITokenService>().ShouldBeOfType<TokenService>();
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
        provider.GetRequiredService<IKeycloakClient>().ShouldBeOfType<KeycloakClient>();
        provider.GetService<ITokenService>().ShouldBeOfType<TokenService>();
        provider.GetService<AppForeach.TokenHandler.Tokens.Refresh.IBackgroundTokenRefreshService>().ShouldNotBeNull();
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
        authenticationSchemeProvider.ShouldNotBeNull();
    }

    [Fact]
    public async Task AddTokenHandler_UsesCookieAsDefaultChallengeAndEnablesSlidingExpiration()
    {
        var services = new ServiceCollection();
        RegisterTokenHandler(services);
        using var serviceProvider = services.BuildServiceProvider();

        var schemes = serviceProvider.GetRequiredService<IAuthenticationSchemeProvider>();
        var cookieOptions = serviceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get("Cookies");

        serviceProvider.GetRequiredService<IOptions<AuthenticationOptions>>().Value.DefaultScheme.ShouldBe("Cookies");
        ((await schemes.GetDefaultChallengeSchemeAsync())?.Name).ShouldBe("oidc");
        cookieOptions.SlidingExpiration.ShouldBeTrue();
        cookieOptions.Cookie.HttpOnly.ShouldBeTrue();
        cookieOptions.Cookie.SecurePolicy.ShouldBe(CookieSecurePolicy.Always);
        cookieOptions.Cookie.SameSite.ShouldBe(SameSiteMode.Lax);
        cookieOptions.Cookie.Name.ShouldBe("session-id");
        cookieOptions.Cookie.MaxAge.ShouldBe(TimeSpan.FromDays(14));
        cookieOptions.ExpireTimeSpan.ShouldBe(TimeSpan.FromDays(14));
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

        cookieOptions.SlidingExpiration.ShouldBeFalse();
        cookieOptions.Cookie.HttpOnly.ShouldBeFalse();
        cookieOptions.Cookie.SecurePolicy.ShouldBe(CookieSecurePolicy.None);
        cookieOptions.Cookie.SameSite.ShouldBe(SameSiteMode.Strict);
        cookieOptions.ExpireTimeSpan.ShouldBe(TimeSpan.FromHours(2));
        cookieOptions.Cookie.MaxAge.ShouldBe(explicitMaxAge ? TimeSpan.FromMinutes(30) : TimeSpan.FromHours(2));
    }

    [Fact]
    public void AddTokenHandler_DoesNotRegisterMvc()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        RegisterTokenHandler(services);

        // Assert: UseTokenHandler maps the token handler endpoints with minimal APIs instead.
        services.ShouldNotContain(s => s.ServiceType == typeof(Microsoft.AspNetCore.Mvc.ApplicationParts.ApplicationPartManager));
        services.ShouldNotContain(s => s.ServiceType == typeof(Microsoft.Extensions.Options.IConfigureOptions<Microsoft.AspNetCore.Mvc.MvcOptions>));
    }

    [Fact]
    public void AddTokenHandler_RegistersAuthorization()
    {
        var services = new ServiceCollection();

        RegisterTokenHandler(services);

        // WebApplication adds UseAuthorization only when this service is registered.
        services.ShouldContain(s => s.ServiceType == typeof(Microsoft.AspNetCore.Authorization.IAuthorizationHandlerProvider));
        services.ShouldContain(s => s.ServiceType == typeof(Microsoft.AspNetCore.Authorization.Policy.IPolicyEvaluator));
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
        result.ShouldBeSameAs(app);
        var names = ((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .Select(endpoint => endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IEndpointNameMetadata>()?.EndpointName)
            .OfType<string>()
            .ToList();
        names.ShouldBe(["TokenHandler.login", "TokenHandler.logout", "TokenHandler.userinfo"]);
    }

    [Fact]
    public void AddTokenHandler_RegistersDistributedMemoryCache()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        RegisterTokenHandler(services);

        // Assert
        services.ShouldContain(s => s.ServiceType == typeof(Microsoft.Extensions.Caching.Distributed.IDistributedCache));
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

        configuredOptions.AccessTokenOptions.RefreshBeforeExpirationInMinutes.ShouldBe(TimeSpan.FromMinutes(2));
        services.ShouldNotContain(descriptor => descriptor.ServiceType == typeof(IHostedService));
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
        schedulers.Count().ShouldBe(enabled == true ? 1 : 0);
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

            configured.BackgroundRefreshOptions.Enabled.ShouldBe(!overrideSettings);
            configured.BackgroundRefreshOptions.PollingIntervalInMinutes.ShouldBe(overrideSettings ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(1));
            configured.AccessTokenOptions.RefreshBeforeExpirationInMinutes.ShouldBe(TimeSpan.FromMinutes(overrideSettings ? 8 : 5));
            services.Count(descriptor => descriptor.ImplementationType == typeof(BackgroundTokenRefreshHostedService)).ShouldBe(overrideSettings ? 0 : 1);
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

        host.Services.GetRequiredService<ITokenService>().ShouldBeSameAs(tokens.Object);
        host.Services.GetRequiredService<ITokenStorageService>().ShouldBeSameAs(storage.Object);
        host.Services.GetRequiredService<IBackgroundTokenRefreshService>().ShouldBeOfType<BackgroundTokenRefreshService>();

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
}
