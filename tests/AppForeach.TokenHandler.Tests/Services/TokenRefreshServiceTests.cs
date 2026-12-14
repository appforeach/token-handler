using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Services;
using AppForeach.TokenHandler.Services.Date_Time_Provider;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Moq;
using Moq.Protected;
using System.IdentityModel.Tokens.Jwt;
using System.Net;

namespace AppForeach.TokenHandler.Tests.Services;

public class TokenRefreshServiceTests
{
    [Fact]
    public void ShouldRefresh_ReturnsFalse_WhenTokenExpiresAfterThreshold()
    {
        var service = CreateService();
        var tokenResponse = new OpenIdConnectMessage
        {
            AccessToken = CreateJwtToken(DateTimeOffset.UtcNow.AddMinutes(10)),
            RefreshToken = "refresh-token"
        };

        var result = service.ShouldRefresh(tokenResponse);

        Assert.False(result);
    }

    [Fact]
    public void ShouldRefresh_ReturnsTrue_WhenTokenExpiresInsideThreshold()
    {
        var service = CreateService();
        var tokenResponse = new OpenIdConnectMessage
        {
            AccessToken = CreateJwtToken(DateTimeOffset.UtcNow.AddMinutes(2)),
            RefreshToken = "refresh-token"
        };

        var result = service.ShouldRefresh(tokenResponse);

        Assert.True(result);
    }

    [Fact]
    public async Task RefreshAsync_ReturnsRefreshedToken_WhenEndpointSucceeds()
    {
        string? requestUri = null;
        string? requestBody = null;
        var handlerMock = new Mock<HttpMessageHandler>();
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Returns<HttpRequestMessage, CancellationToken>(async (request, _) =>
            {
                requestUri = request.RequestUri?.ToString();
                requestBody = await request.Content!.ReadAsStringAsync();
                return new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.OK,
                    Content = new StringContent("""
                    {
                      "access_token": "new-access-token",
                      "refresh_token": "new-refresh-token",
                      "token_type": "Bearer",
                      "expires_in": 3600
                    }
                    """)
                };
            });

        var httpClient = new HttpClient(handlerMock.Object);
        var httpClientFactory = new Mock<IHttpClientFactory>();
        httpClientFactory
            .Setup(factory => factory.CreateClient(ConfigurationExtensions.TokenHandlerHttpClientName))
            .Returns(httpClient);

        var options = Microsoft.Extensions.Options.Options.Create(new TokenHandlerOptions
        {
            AccessTokenOptions = new AccessTokenOptions
            {
                RefreshBeforeExpirationInMinutes = TimeSpan.FromMinutes(4)
            }
        });

        var oidcOptions = new Mock<IOptionsMonitor<OpenIdConnectOptions>>();
        oidcOptions.Setup(monitor => monitor.Get("oidc")).Returns(new OpenIdConnectOptions
        {
            Authority = "https://example.com/realms/poc",
            ClientId = "client-id",
            ClientSecret = "client-secret"
        });
        var service = CreateService(httpClientFactory.Object, options.Value, oidcOptions.Object);
        var tokenResponse = new OpenIdConnectMessage
        {
            AccessToken = CreateJwtToken(DateTimeOffset.UtcNow.AddMinutes(-1)),
            RefreshToken = "refresh-token"
        };

        var refreshedToken = await service.RefreshAsync(tokenResponse);

        Assert.NotNull(refreshedToken);
        Assert.Equal("new-access-token", refreshedToken.AccessToken);
        Assert.Equal("new-refresh-token", refreshedToken.RefreshToken);
        Assert.Equal("https://example.com/realms/poc/protocol/openid-connect/token", requestUri);
        var form = System.Web.HttpUtility.ParseQueryString(requestBody!);
        Assert.Equal("client-id", form["client_id"]);
        Assert.Equal("client-secret", form["client_secret"]);
    }

    private static TokenRefreshService CreateService()
    {
        var httpClientFactory = new Mock<IHttpClientFactory>();
        httpClientFactory
            .Setup(factory => factory.CreateClient(ConfigurationExtensions.TokenHandlerHttpClientName))
            .Returns(new HttpClient(new Mock<HttpMessageHandler>().Object));

        var oidcOptions = new Mock<IOptionsMonitor<OpenIdConnectOptions>>();
        oidcOptions.Setup(monitor => monitor.Get("oidc")).Returns(new OpenIdConnectOptions
        {
            Authority = "https://example.com/realms/poc",
            ClientId = "client-id",
            ClientSecret = "client-secret"
        });

        return CreateService(httpClientFactory.Object, new TokenHandlerOptions
        {
            AccessTokenOptions = new AccessTokenOptions
            {
                RefreshBeforeExpirationInMinutes = TimeSpan.FromMinutes(4)
            }
        }, oidcOptions.Object);
    }

    private static TokenRefreshService CreateService(
        IHttpClientFactory httpClientFactory,
        TokenHandlerOptions options,
        IOptionsMonitor<OpenIdConnectOptions> oidcOptions)
    {
        var dateTimeProvider = Mock.Of<IDateTimeProvider>(provider => provider.GetUtcNow() == DateTimeOffset.UtcNow);
        return new TokenRefreshService(httpClientFactory, Microsoft.Extensions.Options.Options.Create(options), oidcOptions, dateTimeProvider);
    }

    private static string CreateJwtToken(DateTimeOffset expiration)
    {
        var handler = new JwtSecurityTokenHandler();
        var token = new JwtSecurityToken(
            issuer: "test-issuer",
            audience: "test-audience",
            expires: expiration.UtcDateTime,
            notBefore: DateTimeOffset.UtcNow.AddMinutes(-10).UtcDateTime);
        return handler.WriteToken(token);
    }
}
