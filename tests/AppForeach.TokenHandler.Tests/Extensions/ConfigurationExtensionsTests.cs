using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Tests.Extensions;

public class ConfigurationExtensionsTests
{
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

    [Theory]
    [InlineData("Authority")]
    [InlineData("ClientId")]
    [InlineData("ClientSecret")]
    public void AddTokenHandler_ThrowsWhenARequiredOidcOptionIsMissing(string missingOption)
    {
        var services = new ServiceCollection();

        var exception = Assert.Throws<InvalidOperationException>(() => services.AddTokenHandler(options =>
        {
            options.OidcOptions.Authority = missingOption == "Authority" ? null : "https://idp.example/realms/test";
            options.OidcOptions.ClientId = missingOption == "ClientId" ? null : "test-client";
            options.OidcOptions.ClientSecret = missingOption == "ClientSecret" ? null : "test-secret";
        }));

        Assert.Contains($"OidcOptions.{missingOption}", exception.Message);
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
        var customEvents = new OpenIdConnectEvents
        {
            OnRemoteFailure = _ => Task.CompletedTask
        };

        // Act
        var result = RegisterTokenHandler(services, options =>
        {
            options.OidcOptions.Authority = expectedAuthority;
            options.OidcOptions.ClientId = expectedClientId;
            options.OidcOptions.ClientSecret = expectedClientSecret;
            options.OidcOptions.CallbackPath = "/gateway/signin-oidc";
            options.OidcOptions.SignedOutCallbackPath = "/gateway/signout-callback-oidc";
            options.OidcOptions.RequireHttpsMetadata = false;
            options.OidcOptions.Events = customEvents;
            options.RedisConnectionString = "redis.example:6379";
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
        Assert.Equal("redis.example:6379", infrastructureOptions.RedisConnectionString);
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
            options.RefreshBeforeExpirationInMinutes = TimeSpan.FromMinutes(2);
        });

        var serviceProvider = services.BuildServiceProvider();
        var configuredOptions = serviceProvider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value;

        Assert.Equal(TimeSpan.FromMinutes(2), configuredOptions.RefreshBeforeExpirationInMinutes);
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
            configureOptions?.Invoke(options);
        });
    }
}
