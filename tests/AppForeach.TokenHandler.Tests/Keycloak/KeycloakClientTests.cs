using AppForeach.TokenHandler.Configuration;
using AppForeach.TokenHandler.Keycloak;
using AppForeach.TokenHandler.Tests.Common;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Moq;
using System.Net;

namespace AppForeach.TokenHandler.Tests.Keycloak;

public class KeycloakClientTests
{
    [Fact]
    public async Task RefreshAsync_PostsClientCredentialsAndReadsResponse()
    {
        string? requestUri = null;
        string? requestBody = null;
        using var context = new ClientContext(async (request, _) =>
        {
            request.Method.ShouldBe(HttpMethod.Post);
            request.Content!.Headers.ContentType?.MediaType.ShouldBe("application/x-www-form-urlencoded");
            requestUri = request.RequestUri?.ToString();
            requestBody = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                {
                  "access_token": "new-access-token",
                  "expires_in": 3600
                }
                """)
            };
        });
        var refreshed = await context.Client.RefreshAsync("old-refresh-token", default);

        refreshed.ShouldNotBeNull();
        refreshed.AccessToken.ShouldBe("new-access-token");
        refreshed.RefreshToken.ShouldBeEmpty();
        refreshed.IdToken.ShouldBeEmpty();
        refreshed.ExpiresIn.ShouldBe(3600);
        requestUri.ShouldBe("https://example.com/realms/poc/protocol/openid-connect/token");
        var form = System.Web.HttpUtility.ParseQueryString(requestBody!);
        form["grant_type"].ShouldBe("refresh_token");
        form["refresh_token"].ShouldBe("old-refresh-token");
        form["client_id"].ShouldBe("client-id");
        form["client_secret"].ShouldBe("client-secret");
    }

    [Fact]
    public async Task RefreshAsync_ReturnsNull_WhenEndpointRejectsRequest()
    {
        using var context = new ClientContext((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)));

        var result = await context.Client.RefreshAsync("refresh-token", default);

        result.ShouldBeNull();
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("{\"access_token\":\" \"}")]
    public async Task RefreshAsync_ReturnsNull_WhenEndpointOmitsAccessToken(string response)
    {
        using var context = new ClientContext((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(response)
        }));

        var result = await context.Client.RefreshAsync("refresh-token", default);

        result.ShouldBeNull();
    }

    [Fact]
    public async Task RevokeRefreshTokenAsync_PostsClientCredentialsAndReturnsTrue_WhenEndpointAcceptsRequest()
    {
        string? requestUri = null;
        string? requestBody = null;
        using var context = new ClientContext(async (request, _) =>
        {
            request.Method.ShouldBe(HttpMethod.Post);
            request.Content!.Headers.ContentType?.MediaType.ShouldBe("application/x-www-form-urlencoded");
            requestUri = request.RequestUri?.ToString();
            requestBody = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var result = await context.Client.RevokeRefreshTokenAsync("refresh-token", default);

        result.ShouldBeTrue();
        requestUri.ShouldBe("https://example.com/realms/poc/protocol/openid-connect/revoke");
        var form = System.Web.HttpUtility.ParseQueryString(requestBody!);
        form["token"].ShouldBe("refresh-token");
        form["token_type_hint"].ShouldBe("refresh_token");
        form["client_id"].ShouldBe("client-id");
        form["client_secret"].ShouldBe("client-secret");
    }

    [Fact]
    public async Task RevokeRefreshTokenAsync_ReturnsFalse_WhenEndpointRejectsRequest()
    {
        using var context = new ClientContext((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)));

        var result = await context.Client.RevokeRefreshTokenAsync("refresh-token", default);

        result.ShouldBeFalse();
    }

    [Fact]
    public async Task RevokeRefreshTokenAsync_ReturnsFalse_WhenNetworkRequestFails()
    {
        using var context = new ClientContext((_, _) => throw new HttpRequestException("network failure"));

        var result = await context.Client.RevokeRefreshTokenAsync("refresh-token", default);

        result.ShouldBeFalse();
    }

    [Theory]
    [InlineData("secret")]
    [InlineData("{}")]
    [InlineData(null)]
    public async Task RefreshLogsMissingAccessTokenAndLeavesExceptionsToCaller(string? payload)
    {
        var logger = new LoggingTests.Recorder<KeycloakClient>();
        using var context = new ClientContext((_, _) => payload is null
            ? throw new HttpRequestException("secret")
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload) }),
            logger: logger);


        if (payload is null)
            await Should.ThrowAsync<HttpRequestException>(() => context.Client.RefreshAsync("secret", default));
        else if (payload == "{}")
            (await context.Client.RefreshAsync("secret", default)).ShouldBeNull();
        else
            await Should.ThrowAsync<System.Text.Json.JsonException>(() => context.Client.RefreshAsync("secret", default));

        if (payload == "{}")
            logger.Records.ShouldHaveSingleItem().ShouldNotContain("secret", Case.Sensitive);
        else
            logger.Records.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Requests_PropagateCancellation(bool refresh)
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var context = new ClientContext((_, token) => Task.FromCanceled<HttpResponseMessage>(token));

        await Should.ThrowAsync<OperationCanceledException>(() => refresh
            ? context.Client.RefreshAsync("refresh-token", cancellation.Token)
            : context.Client.RevokeRefreshTokenAsync("refresh-token", cancellation.Token));
    }

    private sealed class ClientContext : IDisposable
    {
        private readonly HttpClient httpClient;
        public KeycloakClient Client { get; }

        public ClientContext(
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> sendAsync,
            Microsoft.Extensions.Logging.ILogger<KeycloakClient>? logger = null)
        {
            httpClient = new HttpClient(new DelegateHandler(sendAsync));
            var factory = new Mock<IHttpClientFactory>(MockBehavior.Strict);
            factory.Setup(item => item.CreateClient(TokenHandlerExtensions.TokenHandlerHttpClientName)).Returns(httpClient);

            var options = new Mock<IOptionsMonitor<OpenIdConnectOptions>>();
            options.Setup(item => item.Get("oidc")).Returns(new OpenIdConnectOptions
            {
                Authority = "https://example.com/realms/poc/",
                ClientId = "client-id",
                ClientSecret = "client-secret"
            });

            Client = new KeycloakClient(factory.Object, options.Object,
                logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<KeycloakClient>.Instance);
        }

        public void Dispose() => httpClient.Dispose();
    }

    private sealed class DelegateHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> sendAsync) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => sendAsync(request, cancellationToken);
    }
}
