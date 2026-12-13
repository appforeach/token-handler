using AppForeach.TokenExchange.Options;
using AppForeach.TokenExchange.Extensions;
using AppForeach.TokenExchange.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Yarp.ReverseProxy.Transforms;

namespace AppForeach.TokenExchange.Yarp.Tests;

public class TokenExchangeTransformTests
{
    private const string DestinationPrefix = "http://localhost:5149";

    private readonly Mock<ITokenExchangeService> _tokenExchangeServiceMock = new();
    private readonly TokenExchangeOptions _options = new();

    private TokenExchangeTransform CreateTransform() =>
        new(_tokenExchangeServiceMock.Object, NullLogger<TokenExchangeTransform>.Instance, Microsoft.Extensions.Options.Options.Create(_options));

    private static RequestTransformContext CreateContext(
        string? incomingAuthorization,
        string? forwardedAuthorization = null,
        CancellationToken cancellationToken = default)
    {
        var httpContext = new DefaultHttpContext();
        if (incomingAuthorization is not null)
        {
            httpContext.Request.Headers.Authorization = incomingAuthorization;
        }

        var proxyRequest = new HttpRequestMessage(HttpMethod.Get, DestinationPrefix);
        if (forwardedAuthorization is not null)
        {
            proxyRequest.Headers.TryAddWithoutValidation("Authorization", forwardedAuthorization);
        }

        return new RequestTransformContext
        {
            HttpContext = httpContext,
            ProxyRequest = proxyRequest,
            DestinationPrefix = DestinationPrefix,
            Path = httpContext.Request.Path,
            Query = new QueryTransformContext(httpContext.Request),
            CancellationToken = cancellationToken,
        };
    }

    private void SetupExchange(TokenExchangeResult result) =>
        _tokenExchangeServiceMock
            .Setup(s => s.ExchangeForResourceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IEnumerable<string>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    [Fact]
    public async Task ApplyAsync_WithBearerToken_ForwardsExchangedTokenForDestination()
    {
        SetupExchange(TokenExchangeResult.Success(new TokenExchangeResponse { AccessToken = "exchanged-token" }));
        var context = CreateContext("Bearer session-token", "Bearer session-token");

        await CreateTransform().ApplyAsync(context);

        Assert.Equal("Bearer", context.ProxyRequest.Headers.Authorization?.Scheme);
        Assert.Equal("exchanged-token", context.ProxyRequest.Headers.Authorization?.Parameter);
        _tokenExchangeServiceMock.Verify(
            s => s.ExchangeForResourceAsync("session-token", DestinationPrefix, null, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ApplyAsync_WhenDisabled_DoesNotExchange()
    {
        _options.Enabled = false;
        var context = CreateContext("Bearer session-token", "Bearer session-token");

        await CreateTransform().ApplyAsync(context);

        Assert.Equal("session-token", context.ProxyRequest.Headers.Authorization?.Parameter);
        _tokenExchangeServiceMock.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Basic dXNlcjpwYXNz")]
    public async Task ApplyAsync_WithoutBearerToken_DoesNotExchange(string? authorization)
    {
        var context = CreateContext(authorization);

        await CreateTransform().ApplyAsync(context);

        _tokenExchangeServiceMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ApplyAsync_WhenExchangeFails_KeepsForwardedToken()
    {
        SetupExchange(TokenExchangeResult.Failure("access_denied", "Client not allowed to exchange"));
        var context = CreateContext("Bearer session-token", "Bearer session-token");

        await CreateTransform().ApplyAsync(context);

        Assert.Equal("session-token", context.ProxyRequest.Headers.Authorization?.Parameter);
    }

    [Fact]
    public async Task ApplyAsync_WhenExchangeThrows_KeepsForwardedToken()
    {
        _tokenExchangeServiceMock
            .Setup(s => s.ExchangeForResourceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IEnumerable<string>?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Keycloak unreachable"));
        var context = CreateContext("Bearer session-token", "Bearer session-token");

        await CreateTransform().ApplyAsync(context);

        Assert.Equal("session-token", context.ProxyRequest.Headers.Authorization?.Parameter);
    }

    [Fact]
    public async Task ApplyAsync_WhenExchangeTimesOut_KeepsForwardedToken()
    {
        // HttpClient reports a timeout as TaskCanceledException while the request's own token is not cancelled.
        _tokenExchangeServiceMock
            .Setup(s => s.ExchangeForResourceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IEnumerable<string>?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout"));
        var context = CreateContext("Bearer session-token", "Bearer session-token");

        await CreateTransform().ApplyAsync(context);

        Assert.Equal("session-token", context.ProxyRequest.Headers.Authorization?.Parameter);
    }

    [Fact]
    public async Task ApplyAsync_WhenRequestIsCancelled_PropagatesCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        _tokenExchangeServiceMock
            .Setup(s => s.ExchangeForResourceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IEnumerable<string>?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException());
        var context = CreateContext("Bearer session-token", "Bearer session-token", cts.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateTransform().ApplyAsync(context).AsTask());
    }
}
