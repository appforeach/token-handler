using AppForeach.TokenHandler.Configuration.Extensions;
using AppForeach.TokenHandler.Configuration.Options;
using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Tests.Common;
using AppForeach.TokenHandler.Tokens;
using AppForeach.TokenHandler.Tokens.Options;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Moq;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http;

namespace AppForeach.TokenHandler.Tests.Tokens;

public class TokenServiceTests
{
    private static readonly DateTimeOffset Now = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ShouldRefresh_ReturnsFalse_WhenTokenExpiresAfterThreshold()
    {
        var service = CreateService();
        var token = new OpenIdConnectMessage { AccessToken = CreateJwtToken(Now.AddMinutes(10)) };

        Assert.False(service.ShouldRefresh(token));
    }

    [Fact]
    public void ShouldRefresh_ReturnsTrue_WhenTokenExpiresInsideThreshold()
    {
        var service = CreateService();
        var token = new OpenIdConnectMessage { AccessToken = CreateJwtToken(Now.AddMinutes(2)) };

        Assert.True(service.ShouldRefresh(token));
    }

    [Fact]
    public async Task RefreshAsync_ReturnsRefreshedTokenAndPreservesFieldsOmittedByEndpoint()
    {
        string? requestUri = null;
        string? requestBody = null;
        var service = CreateService(sendAsync: async (request, _) =>
        {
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
        var token = new OpenIdConnectMessage
        {
            AccessToken = "old-access-token",
            RefreshToken = "old-refresh-token",
            IdToken = "old-id-token",
            Scope = "openid profile",
            TokenType = "OldType",
            ExpiresIn = "120"
        };

        var refreshed = await service.RefreshAsync(token);

        Assert.NotNull(refreshed);
        Assert.Equal("new-access-token", refreshed.AccessToken);
        Assert.Equal("old-refresh-token", refreshed.RefreshToken);
        Assert.Equal("old-id-token", refreshed.IdToken);
        Assert.Equal("OldType", refreshed.TokenType);
        Assert.Equal("openid profile", refreshed.Scope);
        Assert.Equal("3600", refreshed.ExpiresIn);
        Assert.Equal("https://example.com/realms/poc/protocol/openid-connect/token", requestUri);
        var form = System.Web.HttpUtility.ParseQueryString(requestBody!);
        Assert.Equal("refresh_token", form["grant_type"]);
        Assert.Equal("old-refresh-token", form["refresh_token"]);
        Assert.Equal("client-id", form["client_id"]);
        Assert.Equal("client-secret", form["client_secret"]);
    }

    [Fact]
    public async Task RefreshAsync_ReturnsNull_WhenEndpointRejectsRequest()
    {
        var service = CreateService(sendAsync: (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)));

        var result = await service.RefreshAsync(new OpenIdConnectMessage { RefreshToken = "refresh-token" });

        Assert.Null(result);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("{\"access_token\":\" \"}")]
    public async Task RefreshAsync_ReturnsNull_WhenEndpointOmitsAccessToken(string response)
    {
        var service = CreateService(sendAsync: (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(response)
        }));

        var result = await service.RefreshAsync(new OpenIdConnectMessage { RefreshToken = "refresh-token" });

        Assert.Null(result);
    }

    [Fact]
    public async Task RefreshAsync_ReplacesRotatedTokensAndPreservesLifetimeWhenOmitted()
    {
        var service = CreateService(sendAsync: (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                {
                  "access_token": "new-access",
                  "refresh_token": "new-refresh",
                  "id_token": "new-id",
                  "token_type": "Bearer",
                  "scope": "openid",
                  "refresh_expires_in": 3600
                }
                """)
        }));
        var token = new OpenIdConnectMessage
        {
            AccessToken = "old-access", RefreshToken = "old-refresh", IdToken = "old-id",
            TokenType = "OldType", Scope = "openid profile", ExpiresIn = "120"
        };

        var refreshed = await service.RefreshAsync(token);

        Assert.NotNull(refreshed);
        Assert.Equal("new-access", refreshed.AccessToken);
        Assert.Equal("new-refresh", refreshed.RefreshToken);
        Assert.Equal("new-id", refreshed.IdToken);
        Assert.Equal("Bearer", refreshed.TokenType);
        Assert.Equal("openid", refreshed.Scope);
        Assert.Equal("120", refreshed.ExpiresIn);
    }

    [Fact]
    public async Task RevokeRefreshTokenAsync_PostsClientCredentialsAndReturnsTrue_WhenEndpointAcceptsRequest()
    {
        string? requestUri = null;
        string? requestBody = null;
        var service = CreateService(sendAsync: async (request, _) =>
        {
            requestUri = request.RequestUri?.ToString();
            requestBody = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var result = await service.RevokeRefreshTokenAsync("refresh-token");

        Assert.True(result);
        Assert.Equal("https://example.com/realms/poc/protocol/openid-connect/revoke", requestUri);
        var form = System.Web.HttpUtility.ParseQueryString(requestBody!);
        Assert.Equal("refresh-token", form["token"]);
        Assert.Equal("refresh_token", form["token_type_hint"]);
        Assert.Equal("client-id", form["client_id"]);
        Assert.Equal("client-secret", form["client_secret"]);
    }

    [Fact]
    public async Task RevokeRefreshTokenAsync_ReturnsFalse_WhenEndpointRejectsRequest()
    {
        var service = CreateService(sendAsync: (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)));

        var result = await service.RevokeRefreshTokenAsync("refresh-token");

        Assert.False(result);
    }

    [Fact]
    public async Task RevokeRefreshTokenAsync_ReturnsFalse_WhenNetworkRequestFails()
    {
        var service = CreateService(sendAsync: (_, _) => throw new HttpRequestException("network failure"));

        var result = await service.RevokeRefreshTokenAsync("refresh-token");

        Assert.False(result);
    }

    [Fact]
    public async Task RevokeRefreshTokenAsync_PropagatesCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var service = CreateService(sendAsync: (_, token) => Task.FromCanceled<HttpResponseMessage>(token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RevokeRefreshTokenAsync("refresh-token", cancellation.Token));
    }

    [Fact]
    public async Task GetAccessToken_ReturnsAccessTokenWhenRefreshIsNotNeeded()
    {
        var token = new OpenIdConnectMessage { AccessToken = CreateJwtToken(Now.AddMinutes(10)) };
        var storage = new Mock<ITokenStorageService>();
        storage.Setup(service => service.GetAsync("session-1", It.IsAny<CancellationToken>())).ReturnsAsync(token);
        var service = CreateService(storage.Object);

        var result = await service.GetAccessToken("session-1");

        Assert.Equal(token.AccessToken, result);
        storage.Verify(store => store.StoreAsync(It.IsAny<string>(), It.IsAny<OpenIdConnectMessage>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetAccessToken_ReturnsNullWhenSessionIsMissing()
    {
        var storage = new Mock<ITokenStorageService>();
        storage.Setup(service => service.GetAsync("missing", It.IsAny<CancellationToken>())).ReturnsAsync((OpenIdConnectMessage?)null);
        var service = CreateService(storage.Object);

        var result = await service.GetAccessToken("missing");

        Assert.Null(result);
    }

    [Fact]
    public async Task GetAccessToken_RefreshesAndStoresTokenWhenRefreshIsNeeded()
    {
        var storedToken = new OpenIdConnectMessage { AccessToken = CreateJwtToken(Now.AddMinutes(2)), RefreshToken = "refresh-token" };
        var storage = new Mock<ITokenStorageService>();
        storage.Setup(service => service.GetAsync("session-1", It.IsAny<CancellationToken>())).ReturnsAsync(storedToken);
        var service = CreateService(storage.Object, (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"access_token":"new-access-token","expires_in":3600}""")
        }));

        var result = await service.GetAccessToken("session-1");

        Assert.Equal("new-access-token", result);
        storage.Verify(store => store.StoreAsync("session-1", It.Is<OpenIdConnectMessage>(message => message.AccessToken == "new-access-token"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetAccessToken_ReturnsNullWhenRefreshFails()
    {
        var storedToken = new OpenIdConnectMessage { AccessToken = CreateJwtToken(Now.AddMinutes(2)), RefreshToken = "refresh-token" };
        var storage = new Mock<ITokenStorageService>();
        storage.Setup(service => service.GetAsync("session-1", It.IsAny<CancellationToken>())).ReturnsAsync(storedToken);
        var service = CreateService(storage.Object, (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)));

        var result = await service.GetAccessToken("session-1");

        Assert.Null(result);
        storage.Verify(store => store.StoreAsync(It.IsAny<string>(), It.IsAny<OpenIdConnectMessage>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetAccessToken_ReturnsNullWhenStoredTokenHasNoAccessToken()
    {
        var storage = new Mock<ITokenStorageService>();
        storage.Setup(service => service.GetAsync("session-1", It.IsAny<CancellationToken>())).ReturnsAsync(new OpenIdConnectMessage());
        var service = CreateService(storage.Object);

        var result = await service.GetAccessToken("session-1");

        Assert.Null(result);
    }

    private static TokenService CreateService(
        ITokenStorageService? storage = null,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? sendAsync = null)
    {
        var handler = new DelegateHandler(sendAsync ?? ((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError))));
        var httpClientFactory = new Mock<IHttpClientFactory>();
        httpClientFactory.Setup(factory => factory.CreateClient(ConfigurationExtensions.TokenHandlerHttpClientName)).Returns(new HttpClient(handler));

        var oidcOptions = new Mock<IOptionsMonitor<OpenIdConnectOptions>>();
        oidcOptions.Setup(monitor => monitor.Get("oidc")).Returns(new OpenIdConnectOptions
        {
            Authority = "https://example.com/realms/poc",
            ClientId = "client-id",
            ClientSecret = "client-secret"
        });

        var dateTimeProvider = Mock.Of<IDateTimeProvider>(provider => provider.GetUtcNow() == Now);
        var options = Microsoft.Extensions.Options.Options.Create(new TokenHandlerOptions
        {
            AccessTokenOptions = new AccessTokenOptions { RefreshBeforeExpirationInMinutes = TimeSpan.FromMinutes(4) }
        });

        return new TokenService(storage ?? Mock.Of<ITokenStorageService>(), httpClientFactory.Object, options, oidcOptions.Object,
            dateTimeProvider, TestLockProvider.CreateSessionLocks());
    }

    private static string CreateJwtToken(DateTimeOffset expiration)
    {
        var handler = new JwtSecurityTokenHandler();
        return handler.WriteToken(new JwtSecurityToken(
            issuer: "test-issuer",
            audience: "test-audience",
            expires: expiration.UtcDateTime,
            notBefore: Now.AddMinutes(-10).UtcDateTime));
    }

    private sealed class DelegateHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> sendAsync) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => sendAsync(request, cancellationToken);
    }
}
