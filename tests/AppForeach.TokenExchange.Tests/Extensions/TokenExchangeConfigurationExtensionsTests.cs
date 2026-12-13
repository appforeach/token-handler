using AppForeach.TokenExchange.Options;
using AppForeach.TokenExchange.Extensions;
using AppForeach.TokenExchange.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenExchange.Tests.Extensions;

public class TokenExchangeConfigurationExtensionsTests
{
    [Fact]
    public void AddTokenExchange_RegistersRequiredServices()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        var result = services.AddTokenExchange();

        // Assert
        Assert.Same(services, result);
        Assert.Contains(services, s => s.ServiceType == typeof(ITokenExchangeService) && s.ImplementationType == typeof(TokenExchangeService));
        Assert.Contains(services, s => s.ServiceType == typeof(TokenExchangeDelegatingHandler));
        Assert.Contains(services, s => s.ServiceType == typeof(IHttpContextAccessor));
    }

    [Fact]
    public void AddTokenExchange_RegistersServicesWithCorrectLifetime()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        services.AddTokenExchange();

        // Assert
        var tokenExchangeServiceDescriptor = Assert.Single(services, s => s.ServiceType == typeof(ITokenExchangeService));
        Assert.Equal(ServiceLifetime.Scoped, tokenExchangeServiceDescriptor.Lifetime);

        var delegatingHandlerDescriptor = Assert.Single(services, s => s.ServiceType == typeof(TokenExchangeDelegatingHandler));
        Assert.Equal(ServiceLifetime.Transient, delegatingHandlerDescriptor.Lifetime);
    }

    [Fact]
    public void AddTokenExchange_EnablesTokenExchangeByDefault()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        services.AddTokenExchange();

        // Assert
        var options = services.BuildServiceProvider().GetRequiredService<IOptions<TokenExchangeOptions>>();
        Assert.True(options.Value.Enabled);
    }

    [Fact]
    public void AddTokenExchange_AppliesConfigureCallback()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        services.AddTokenExchange(options =>
        {
            options.Authority = "https://keycloak.example.com/realms/poc";
            options.ClientId = "bff";
            options.ClientSecret = "secret";
            options.Enabled = false;
        });

        // Assert
        var options = services.BuildServiceProvider().GetRequiredService<IOptions<TokenExchangeOptions>>().Value;
        Assert.Equal("https://keycloak.example.com/realms/poc", options.Authority);
        Assert.Equal("bff", options.ClientId);
        Assert.Equal("secret", options.ClientSecret);
        Assert.False(options.Enabled);
    }

    [Fact]
    public void AddTokenExchange_RegistersTokenExchangeHttpClient()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        services.AddTokenExchange();

        // Assert
        var httpClientFactory = services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>();
        Assert.NotNull(httpClientFactory.CreateClient(TokenExchangeConfigurationExtensions.TokenExchangeHttpClientName));
    }

    [Fact]
    public void AddTokenExchange_ResolvesServiceAndHandler()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddLogging();

        // Act
        services.AddTokenExchange();

        // Assert
        using var scope = services.BuildServiceProvider().CreateScope();
        Assert.IsType<TokenExchangeService>(scope.ServiceProvider.GetRequiredService<ITokenExchangeService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<TokenExchangeDelegatingHandler>());
    }

    [Fact]
    public void AddTokenExchange_CalledTwice_DoesNotDuplicateServices()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        services.AddTokenExchange();
        services.AddTokenExchange();

        // Assert
        Assert.Single(services, s => s.ServiceType == typeof(ITokenExchangeService));
        Assert.Single(services, s => s.ServiceType == typeof(TokenExchangeDelegatingHandler));
    }
}
