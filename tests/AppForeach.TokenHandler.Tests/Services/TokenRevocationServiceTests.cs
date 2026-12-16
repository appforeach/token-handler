using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Moq;
using Moq.Protected;
using System.Net;

namespace AppForeach.TokenHandler.Tests.Services;

public class TokenRevocationServiceTests
{
    [Fact]
    public async Task RevokeRefreshTokenAsync_PostsTheTokenAndClientCredentialsToTheRevocationEndpoint()
    {
        HttpMethod? method = null;
        string? requestUri = null;
        string? requestBody = null;
        var service = CreateService(async request =>
        {
            method = request.Method;
            requestUri = request.RequestUri?.ToString();
            requestBody = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var revoked = await service.RevokeRefreshTokenAsync("refresh-token");

        Assert.True(revoked);
        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal("https://example.com/realms/poc/protocol/openid-connect/revoke", requestUri);
        var form = System.Web.HttpUtility.ParseQueryString(requestBody!);
        Assert.Equal("refresh-token", form["token"]);
        Assert.Equal("refresh_token", form["token_type_hint"]);
        Assert.Equal("client-id", form["client_id"]);
        Assert.Equal("client-secret", form["client_secret"]);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task RevokeRefreshTokenAsync_ReturnsFalse_OnAnErrorResponse(HttpStatusCode statusCode)
    {
        var service = CreateService(_ => Task.FromResult(new HttpResponseMessage(statusCode)));

        Assert.False(await service.RevokeRefreshTokenAsync("refresh-token"));
    }

    [Fact]
    public async Task RevokeRefreshTokenAsync_ReturnsFalse_WhenTheIdentityProviderCannotBeReached()
    {
        var service = CreateService(_ => throw new HttpRequestException("connection refused"));

        Assert.False(await service.RevokeRefreshTokenAsync("refresh-token"));
    }

    [Fact]
    public async Task RevokeRefreshTokenAsync_LetsCancellationPropagate()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var service = CreateService(_ => throw new TaskCanceledException());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.RevokeRefreshTokenAsync("refresh-token", cancellation.Token));
    }

    private static TokenRevocationService CreateService(Func<HttpRequestMessage, Task<HttpResponseMessage>> send)
    {
        var handlerMock = new Mock<HttpMessageHandler>();
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Returns<HttpRequestMessage, CancellationToken>((request, _) => send(request));

        var httpClientFactory = new Mock<IHttpClientFactory>();
        httpClientFactory
            .Setup(factory => factory.CreateClient(ConfigurationExtensions.TokenHandlerHttpClientName))
            .Returns(new HttpClient(handlerMock.Object));

        var oidcOptions = new Mock<IOptionsMonitor<OpenIdConnectOptions>>();
        oidcOptions.Setup(monitor => monitor.Get("oidc")).Returns(new OpenIdConnectOptions
        {
            Authority = "https://example.com/realms/poc/",
            ClientId = "client-id",
            ClientSecret = "client-secret"
        });

        return new TokenRevocationService(httpClientFactory.Object, oidcOptions.Object);
    }
}
