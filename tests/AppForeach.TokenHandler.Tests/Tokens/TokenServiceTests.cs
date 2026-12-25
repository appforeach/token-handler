using AppForeach.TokenHandler.Configuration;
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

        service.ShouldRefresh(token).ShouldBeFalse();
    }

    [Fact]
    public void ShouldRefresh_ReturnsTrue_WhenTokenExpiresInsideThreshold()
    {
        var service = CreateService();
        var token = new OpenIdConnectMessage { AccessToken = CreateJwtToken(Now.AddMinutes(2)) };

        service.ShouldRefresh(token).ShouldBeTrue();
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

        refreshed.ShouldNotBeNull();
        refreshed.AccessToken.ShouldBe("new-access-token");
        refreshed.RefreshToken.ShouldBe("old-refresh-token");
        refreshed.IdToken.ShouldBe("old-id-token");
        refreshed.TokenType.ShouldBe("OldType");
        refreshed.Scope.ShouldBe("openid profile");
        refreshed.ExpiresIn.ShouldBe("3600");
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
        var service = CreateService(sendAsync: (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)));

        var result = await service.RefreshAsync(new OpenIdConnectMessage { RefreshToken = "refresh-token" });

        result.ShouldBeNull();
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

        result.ShouldBeNull();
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

        refreshed.ShouldNotBeNull();
        refreshed.AccessToken.ShouldBe("new-access");
        refreshed.RefreshToken.ShouldBe("new-refresh");
        refreshed.IdToken.ShouldBe("new-id");
        refreshed.TokenType.ShouldBe("Bearer");
        refreshed.Scope.ShouldBe("openid");
        refreshed.ExpiresIn.ShouldBe("120");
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
        var service = CreateService(sendAsync: (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)));

        var result = await service.RevokeRefreshTokenAsync("refresh-token");

        result.ShouldBeFalse();
    }

    [Fact]
    public async Task RevokeRefreshTokenAsync_ReturnsFalse_WhenNetworkRequestFails()
    {
        var service = CreateService(sendAsync: (_, _) => throw new HttpRequestException("network failure"));

        var result = await service.RevokeRefreshTokenAsync("refresh-token");

        result.ShouldBeFalse();
    }

    [Fact]
    public async Task RevokeRefreshTokenAsync_PropagatesCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var service = CreateService(sendAsync: (_, token) => Task.FromCanceled<HttpResponseMessage>(token));

        await Should.ThrowAsync<OperationCanceledException>(() => service.RevokeRefreshTokenAsync("refresh-token", cancellation.Token));
    }

    [Fact]
    public async Task GetAccessToken_ReturnsAccessTokenWhenRefreshIsNotNeeded()
    {
        var token = new OpenIdConnectMessage { AccessToken = CreateJwtToken(Now.AddMinutes(10)) };
        var storage = new Mock<ITokenStorageService>();
        storage.Setup(service => service.GetAsync("session-1", It.IsAny<CancellationToken>())).ReturnsAsync(token);
        var service = CreateService(storage.Object);

        var result = await service.GetAccessToken("session-1");

        result.ShouldBe(token.AccessToken);
        storage.Verify(store => store.StoreAsync(It.IsAny<string>(), It.IsAny<OpenIdConnectMessage>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetAccessToken_ReturnsNullWhenSessionIsMissing()
    {
        var storage = new Mock<ITokenStorageService>();
        storage.Setup(service => service.GetAsync("missing", It.IsAny<CancellationToken>())).ReturnsAsync((OpenIdConnectMessage?)null);
        var service = CreateService(storage.Object);

        var result = await service.GetAccessToken("missing");

        result.ShouldBeNull();
    }

    [Fact]
    public async Task GetAccessToken_ReturnsStoredTokenWithoutRefreshingWhenNearExpiry()
    {
        var storedToken = new OpenIdConnectMessage { AccessToken = CreateJwtToken(Now.AddMinutes(2)), RefreshToken = "refresh-token" };
        var storage = new Mock<ITokenStorageService>();
        storage.Setup(service => service.GetAsync("session-1", It.IsAny<CancellationToken>())).ReturnsAsync(storedToken);
        var service = CreateService(storage.Object, (_, _) => throw new InvalidOperationException("Unexpected token endpoint request."));

        var result = await service.GetAccessToken("session-1");

        result.ShouldBe(storedToken.AccessToken);
        storage.Verify(store => store.StoreAsync(It.IsAny<string>(), It.IsAny<OpenIdConnectMessage>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetAccessToken_ReturnsNullWhenStoredTokenHasNoAccessToken()
    {
        var storage = new Mock<ITokenStorageService>();
        storage.Setup(service => service.GetAsync("session-1", It.IsAny<CancellationToken>())).ReturnsAsync(new OpenIdConnectMessage());
        var service = CreateService(storage.Object);

        var result = await service.GetAccessToken("session-1");

        result.ShouldBeNull();
    }

    [Theory]
    [InlineData("secret")]
    [InlineData("{}")]
    [InlineData(null)]
    public async Task RefreshLogsMissingAccessTokenAndLeavesExceptionsToCaller(string? payload)
    {
        var logger = new LoggingTests.Recorder<TokenService>();
        var service = CreateService(sendAsync: (_, _) => payload is null
            ? throw new HttpRequestException("secret")
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload) }),
            logger: logger);
        var tokens = new OpenIdConnectMessage { RefreshToken = "secret" };

        if (payload is null)
            await Should.ThrowAsync<HttpRequestException>(() => service.RefreshAsync(tokens));
        else if (payload == "{}")
            (await service.RefreshAsync(tokens)).ShouldBeNull();
        else
            await Should.ThrowAsync<System.Text.Json.JsonException>(() => service.RefreshAsync(tokens));

        if (payload == "{}")
            logger.Records.ShouldHaveSingleItem().ShouldNotContain("secret", Case.Sensitive);
        else
            logger.Records.ShouldBeEmpty();
    }

    private static TokenService CreateService(
        ITokenStorageService? storage = null,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? sendAsync = null, Microsoft.Extensions.Logging.ILogger<TokenService>? logger = null)
    {
        var handler = new DelegateHandler(sendAsync ?? ((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError))));
        var httpClientFactory = new Mock<IHttpClientFactory>();
        httpClientFactory.Setup(factory => factory.CreateClient(TokenHandlerExtensions.TokenHandlerHttpClientName)).Returns(new HttpClient(handler));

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
            dateTimeProvider, TestLockProvider.CreateSessionLocks(), new SessionLifecycle(Microsoft.Extensions.Logging.Abstractions.NullLogger<SessionLifecycle>.Instance), logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<TokenService>.Instance, Mock.Of<ISessionService>());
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
