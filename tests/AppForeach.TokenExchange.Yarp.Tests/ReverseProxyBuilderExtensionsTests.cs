using AppForeach.TokenExchange.Extensions;
using AppForeach.TokenExchange.Services;
using AppForeach.TokenExchange.Yarp.Extensions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Transforms.Builder;

namespace AppForeach.TokenExchange.Yarp.Tests;

public class ReverseProxyBuilderExtensionsTests
{
    [Fact]
    public void AddTokenExchangeTransform_RegistersScopedTransform()
    {
        var services = new ServiceCollection();

        services.AddReverseProxy().AddTokenExchangeTransform();

        var descriptor = Assert.Single(services, s => s.ServiceType == typeof(TokenExchangeTransform));
        Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
    }

    [Fact]
    public async Task AddTokenExchangeTransform_AppliesTransformToEveryRoute()
    {
        // Arrange: a proxy whose routes get the transform, and an exchange service that returns a fixed token.
        var exchangeServiceMock = new Mock<ITokenExchangeService>();
        exchangeServiceMock
            .Setup(s => s.ExchangeForResourceAsync("session-token", "http://api:8080", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TokenExchangeResult.Success(new TokenExchangeResponse { AccessToken = "exchanged-token" }));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddReverseProxy().AddTokenExchangeTransform();
        services.AddTokenExchange();
        services.AddScoped(_ => exchangeServiceMock.Object);

        await using var provider = services.BuildServiceProvider();
        var transformer = provider.GetRequiredService<ITransformBuilder>()
            .Build(new RouteConfig { RouteId = "api", ClusterId = "apiCluster", Match = new RouteMatch { Path = "/{**catch-all}" } }, cluster: null);

        await using var scope = provider.CreateAsyncScope();
        var httpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        httpContext.Request.Method = HttpMethods.Get;
        httpContext.Request.Headers.Authorization = "Bearer session-token";
        using var proxyRequest = new HttpRequestMessage();

        // Act: run the route's request transforms the way YARP does before forwarding.
        await transformer.TransformRequestAsync(httpContext, proxyRequest, "http://api:8080", CancellationToken.None);

        // Assert
        Assert.Equal("exchanged-token", proxyRequest.Headers.Authorization?.Parameter);
    }
}
