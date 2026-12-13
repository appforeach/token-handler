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
        services.AddTokenHandler(options => options.AdditionalScopes = ["api-audience", "internalapi-audience"]);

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
    public void AddTokenHandler_WithNullOptions_RegistersServicesWithDefaultOptions()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        var result = services.AddTokenHandler(null!);

        // Assert
        Assert.Same(services, result);
        var serviceProvider = services.BuildServiceProvider();

        var options = serviceProvider.GetService<IOptions<TokenHandlerOptions>>();
        Assert.NotNull(options);
    }

    [Fact]
    public void AddTokenHandler_WithCustomOptions_ConfiguresOptions()
    {
        // Arrange
        var services = new ServiceCollection();
        var expectedAuthority = "https://custom.authority.com";
        var expectedClientId = "custom-client-id";
        var expectedClientSecret = "custom-secret";
        var expectedRealm = "custom-realm";

        // Act
        var result = services.AddTokenHandler(options =>
        {
            options.Authority = expectedAuthority;
            options.ClientId = expectedClientId;
            options.ClientSecret = expectedClientSecret;
            options.Realm = expectedRealm;
        });

        // Assert
        Assert.Same(services, result);
        var serviceProvider = services.BuildServiceProvider();

        var configuredOptions = serviceProvider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value;
        Assert.Equal(expectedAuthority, configuredOptions.Authority);
        Assert.Equal(expectedClientId, configuredOptions.ClientId);
        Assert.Equal(expectedClientSecret, configuredOptions.ClientSecret);
        Assert.Equal(expectedRealm, configuredOptions.Realm);
    }

    [Fact]
    public void AddTokenHandler_RegistersMemoryCacheServices()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        services.AddTokenHandler(options => { });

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
        services.AddTokenHandler(options => { });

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
        services.AddTokenHandler(options => { });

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

        services.AddTokenHandler(options => { });

        var serviceProvider = services.BuildServiceProvider();
        Assert.NotNull(serviceProvider.GetService<ITokenStorageService>());
        Assert.NotNull(serviceProvider.GetService<ITokenRefreshService>());
    }

    [Fact]
    public void AddTokenHandler_DoesNotRegisterTokenExchange()
    {
        // Token exchange lives in AppForeach.TokenExchange and is opted into with AddTokenExchange.
        var services = new ServiceCollection();

        services.AddTokenHandler(options => { });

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
        services.AddTokenHandler(options =>
        {
            options.Authority = "https://test.authority.com";
            options.ClientId = "test-client";
            options.ClientSecret = "test-secret";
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
        services.AddTokenHandler(options => { });

        // Assert: the host maps the endpoints with MapTokenHandlerEndpoints instead.
        Assert.DoesNotContain(services, s => s.ServiceType == typeof(Microsoft.AspNetCore.Mvc.ApplicationParts.ApplicationPartManager));
        Assert.DoesNotContain(services, s => s.ServiceType == typeof(Microsoft.Extensions.Options.IConfigureOptions<Microsoft.AspNetCore.Mvc.MvcOptions>));
    }

    [Fact]
    public void AddTokenHandler_RegistersAuthorization()
    {
        var services = new ServiceCollection();

        services.AddTokenHandler(options => { });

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
        services.AddTokenHandler(options => { });

        // Assert
        Assert.Contains(services, s => s.ServiceType == typeof(Microsoft.Extensions.Caching.Distributed.IDistributedCache));
    }

    [Fact]
    public void AddExpiringTokensRefreshInfrastructure_ConfiguresRefreshThreshold()
    {
        var services = new ServiceCollection();

        services.AddExpiringTokensRefreshInfrastructure(options =>
        {
            options.RefreshBeforeExpirationInMinutes = TimeSpan.FromMinutes(2);
        });

        var serviceProvider = services.BuildServiceProvider();
        var configuredOptions = serviceProvider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value;

        Assert.Equal(TimeSpan.FromMinutes(2), configuredOptions.RefreshBeforeExpirationInMinutes);
    }
}
