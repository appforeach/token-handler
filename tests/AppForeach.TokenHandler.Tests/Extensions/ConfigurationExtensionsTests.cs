using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Moq;
using System.Security.Claims;

namespace AppForeach.TokenHandler.Tests.Extensions;

public class ConfigurationExtensionsTests
{
    [Fact]
    public async Task OnTokenValidated_UsesConfiguredSessionCookieNameAndAttributes()
    {
        var configuredEventInvoked = false;
        var tokenService = new Mock<ITokenService>();
        tokenService.Setup(service => service.CreateSession(It.IsAny<OpenIdConnectMessage>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("session-from-token-service");
        var services = new ServiceCollection();
        services.AddSingleton(tokenService.Object);
        RegisterTokenHandler(services, options =>
        {
            options.AuthenticationCookieName = "custom-session";
            options.CookieOptions.HttpOnly = false;
            options.CookieOptions.Secure = false;
            options.CookieOptions.SameSite = SameSiteMode.Strict;
            options.CookieOptions.Path = "/custom";
            options.OidcOptions.Events = new OpenIdConnectEvents
            {
                OnTokenValidated = _ =>
                {
                    configuredEventInvoked = true;
                    return Task.CompletedTask;
                }
            };
        });
        using var serviceProvider = services.BuildServiceProvider();
        var oidcOptions = serviceProvider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("oidc");
        var httpContext = new DefaultHttpContext { RequestServices = serviceProvider };
        var context = new TokenValidatedContext(
            httpContext,
            new AuthenticationScheme("oidc", "oidc", typeof(OpenIdConnectHandler)),
            oidcOptions,
            new ClaimsPrincipal(),
            new AuthenticationProperties())
        {
            TokenEndpointResponse = new OpenIdConnectMessage { AccessToken = "access-token" },
            ProtocolMessage = new OpenIdConnectMessage()
        };

        await oidcOptions.Events.OnTokenValidated(context);

        Assert.Contains(httpContext.Response.Headers.SetCookie, cookie =>
            cookie!.StartsWith("custom-session=session-from-token-service")
            && cookie.Contains("path=/custom", StringComparison.OrdinalIgnoreCase)
            && cookie.Contains("SameSite=Strict", StringComparison.OrdinalIgnoreCase)
            && !cookie.Contains("httponly", StringComparison.OrdinalIgnoreCase)
            && !cookie.Contains("secure", StringComparison.OrdinalIgnoreCase));
        tokenService.Verify(service => service.CreateSession(context.TokenEndpointResponse, It.IsAny<CancellationToken>()), Times.Once);
        Assert.True(configuredEventInvoked);
        Assert.Null(context.Properties?.RedirectUri);
    }

    [Fact]
    public void AddTokenHandler_RequestsAdditionalScopesAtLogin()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        RegisterTokenHandler(services, options =>
        {
            options.OidcOptions.Scope.Add("api-audience");
            options.OidcOptions.Scope.Add("internalapi-audience");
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
        services.AddTokenHandler(options => options.CacheOptions.RedisConnectionString = "redis.example:6379");
        using var serviceProvider = services.BuildServiceProvider();

        var exception = Assert.Throws<InvalidOperationException>(
            () => serviceProvider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value);

        Assert.Contains("OidcOptions.Authority", exception.Message);
        Assert.Contains("OidcOptions.ClientId", exception.Message);
        Assert.Contains("OidcOptions.ClientSecret", exception.Message);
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
        var result = RegisterTokenHandler(services, options =>
        {
            configureCalls++;
            options.OidcOptions.Authority = expectedAuthority;
            options.OidcOptions.ClientId = expectedClientId;
            options.OidcOptions.ClientSecret = expectedClientSecret;
            options.OidcOptions.CallbackPath = "/gateway/signin-oidc";
            options.OidcOptions.SignedOutCallbackPath = "/gateway/signout-callback-oidc";
            options.OidcOptions.RequireHttpsMetadata = false;
            options.OidcOptions.Events = customEvents;
            options.CacheOptions.RedisConnectionString = "redis.example:6379";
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
        Assert.Same(customEvents, configuredOptions.Events);
        Assert.NotNull(configuredOptions.Events.OnRemoteFailure);
        Assert.NotNull(configuredOptions.Events.OnTokenValidated);

        var infrastructureOptions = serviceProvider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value;
        Assert.Equal("redis.example:6379", infrastructureOptions.CacheOptions.RedisConnectionString);
        Assert.Equal(
            "redis.example:6379",
            serviceProvider.GetRequiredService<IOptions<Microsoft.Extensions.Caching.StackExchangeRedis.RedisCacheOptions>>().Value.Configuration);
        Assert.Equal(1, configureCalls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AddExpiringTokensRefreshInfrastructure_ThrowsWhenOptionsAreResolvedWithoutRedisConnectionString(string? connectionString)
    {
        var services = new ServiceCollection();
        services.AddExpiringTokensRefreshInfrastructure(options =>
        {
            options.CacheOptions.RedisConnectionString = connectionString!;
            options.OidcOptions.Authority = "https://idp.example/realms/test";
            options.OidcOptions.ClientId = "refresh-worker";
            options.OidcOptions.ClientSecret = "test-secret";
        });
        using var serviceProvider = services.BuildServiceProvider();

        var exception = Assert.Throws<InvalidOperationException>(
            () => serviceProvider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value);

        Assert.Contains("Redis:ConnectionString", exception.Message);
    }

    [Fact]
    public void AddExpiringTokensRefreshInfrastructure_UsesConfiguredRedisConnectionString()
    {
        var services = new ServiceCollection();
        services.AddExpiringTokensRefreshInfrastructure(options =>
        {
            options.CacheOptions.RedisConnectionString = "redis.example:6379";
            options.OidcOptions.Authority = "https://idp.example/realms/test";
            options.OidcOptions.ClientId = "refresh-worker";
            options.OidcOptions.ClientSecret = "test-secret";
        });

        using var serviceProvider = services.BuildServiceProvider();
        var redisOptions = serviceProvider
            .GetRequiredService<IOptions<Microsoft.Extensions.Caching.StackExchangeRedis.RedisCacheOptions>>()
            .Value;

        Assert.Equal("redis.example:6379", redisOptions.Configuration);
    }

    [Fact]
    public void AddTokenHandler_RegistersMemoryCacheServices()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        RegisterTokenHandler(services);

        // Assert
        var serviceProvider = services.BuildServiceProvider();
        var hybridCache = serviceProvider.GetService<HybridCache>();
        Assert.NotNull(hybridCache);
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
    public void AddTokenHandler_RegistersTokenRefreshServices()
    {
        var services = new ServiceCollection();

        RegisterTokenHandler(services);

        var serviceProvider = services.BuildServiceProvider();
        Assert.NotNull(serviceProvider.GetService<ITokenStorageService>());
        Assert.NotNull(serviceProvider.GetService<ITokenRefreshService>());
        Assert.NotNull(serviceProvider.GetService<ITokenService>());
        Assert.NotNull(serviceProvider.GetService<AppForeach.TokenHandler.Services.Expiring_Sessions_Refresh.IExpiringTokensRefreshService>());
    }

    [Fact]
    public void AddTokenHandler_DoesNotRegisterTokenExchange()
    {
        // Token exchange lives in AppForeach.TokenExchange and is opted into with AddTokenExchange.
        var services = new ServiceCollection();

        RegisterTokenHandler(services);

        // ToString() includes generic arguments, so IConfigureOptions<TokenExchangeOptions> would be caught too.
        Assert.DoesNotContain(services, s =>
            s.ServiceType.ToString().Contains("TokenExchange", StringComparison.Ordinal)
            || (s.ImplementationType?.ToString().Contains("TokenExchange", StringComparison.Ordinal) ?? false));
    }

    [Fact]
    public void AddTokenHandler_RegistersAuthentication()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        RegisterTokenHandler(services, options =>
        {
            options.OidcOptions.Authority = "https://test.authority.com";
            options.OidcOptions.ClientId = "test-client";
            options.OidcOptions.ClientSecret = "test-secret";
        });

        // Assert
        var serviceProvider = services.BuildServiceProvider();
        var authenticationSchemeProvider = serviceProvider.GetService<IAuthenticationSchemeProvider>();
        Assert.NotNull(authenticationSchemeProvider);
    }

    [Fact]
    public void AddTokenHandler_DoesNotRegisterMvc()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        RegisterTokenHandler(services);

        // Assert: the host maps the endpoints with MapTokenHandlerEndpoints instead.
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
    public void UseTokenHandler_RegistersMiddleware()
    {
        // Arrange
        var services = new ServiceCollection();
        var appBuilder = new ApplicationBuilder(services.BuildServiceProvider());

        // Act
        var result = appBuilder.UseTokenHandler();

        // Assert
        Assert.Same(appBuilder, result);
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
            options.OidcOptions.Authority = "https://idp.example/realms/test";
            options.OidcOptions.ClientId = "refresh-worker";
            options.OidcOptions.ClientSecret = "test-secret";
            options.AccessTokenOptions.RefreshBeforeExpirationInMinutes = TimeSpan.FromMinutes(2);
            options.CacheOptions.RedisConnectionString = "redis.example:6379";
        });

        var serviceProvider = services.BuildServiceProvider();
        var configuredOptions = serviceProvider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value;

        Assert.Equal(TimeSpan.FromMinutes(2), configuredOptions.AccessTokenOptions.RefreshBeforeExpirationInMinutes);
    }

    private static IServiceCollection RegisterTokenHandler(
        IServiceCollection services,
        Action<TokenHandlerOptions>? configureOptions = null)
    {
        return services.AddTokenHandler(options =>
        {
            options.OidcOptions.Authority = "https://idp.example/realms/test";
            options.OidcOptions.ClientId = "test-client";
            options.OidcOptions.ClientSecret = "test-secret";
            options.CacheOptions.RedisConnectionString = "redis.example:6379";
            configureOptions?.Invoke(options);
        });
    }
}
