using AppForeach.TokenHandler.Configuration;
using AppForeach.TokenHandler.Keycloak;
using AppForeach.TokenHandler.Sessions;
using AppForeach.TokenHandler.Tests.Common;
using AppForeach.TokenHandler.Tokens;
using AppForeach.TokenHandler.Tokens.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Moq;
using System.IdentityModel.Tokens.Jwt;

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
        var client = new Mock<IKeycloakClient>();
        client.Setup(item => item.RefreshAsync("old-refresh-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OAuthTokenResponse { AccessToken = "new-access-token", ExpiresIn = 3600 });
        var service = CreateService(client: client.Object);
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
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task RefreshAsync_SkipsKeycloakWithoutRefreshToken(string? refreshToken)
    {
        var client = new Mock<IKeycloakClient>(MockBehavior.Strict);
        var service = CreateService(client: client.Object);

        var result = await service.RefreshAsync(new OpenIdConnectMessage { RefreshToken = refreshToken });

        result.ShouldBeNull();
        client.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RefreshAsync_ReturnsNullWhenClientReturnsNull()
    {
        var client = new Mock<IKeycloakClient>();
        client.Setup(item => item.RefreshAsync("refresh-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync((OAuthTokenResponse?)null);
        var service = CreateService(client: client.Object);

        (await service.RefreshAsync(new OpenIdConnectMessage { RefreshToken = "refresh-token" })).ShouldBeNull();
    }

    [Fact]
    public async Task RefreshAsync_ReplacesRotatedTokensAndPreservesLifetimeWhenOmitted()
    {
        var client = new Mock<IKeycloakClient>();
        client.Setup(item => item.RefreshAsync("old-refresh", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OAuthTokenResponse
            {
                AccessToken = "new-access",
                RefreshToken = "new-refresh",
                IdToken = "new-id",
                TokenType = "Bearer",
                Scope = "openid"
            });
        var service = CreateService(client: client.Object);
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RevokeRefreshTokenAsync_ForwardsTokenAndCancellation(bool accepted)
    {
        using var cancellation = new CancellationTokenSource();
        var client = new Mock<IKeycloakClient>(MockBehavior.Strict);
        client.Setup(item => item.RevokeRefreshTokenAsync("refresh-token", cancellation.Token)).ReturnsAsync(accepted);
        var service = CreateService(client: client.Object);

        var result = await service.RevokeRefreshTokenAsync("refresh-token", cancellation.Token);

        result.ShouldBe(accepted);
        client.Verify(item => item.RevokeRefreshTokenAsync("refresh-token", cancellation.Token), Times.Once);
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
        var service = CreateService(storage.Object);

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

    private static TokenService CreateService(ITokenStorageService? storage = null, IKeycloakClient? client = null)
    {
        var dateTimeProvider = Mock.Of<IDateTimeProvider>(provider => provider.GetUtcNow() == Now);
        var options = Microsoft.Extensions.Options.Options.Create(new TokenHandlerOptions
        {
            AccessTokenOptions = new AccessTokenOptions { RefreshBeforeExpirationInMinutes = TimeSpan.FromMinutes(4) }
        });

        return new TokenService(storage ?? Mock.Of<ITokenStorageService>(), client ?? Mock.Of<IKeycloakClient>(MockBehavior.Strict), options,
            dateTimeProvider, TestLockProvider.CreateSessionLocks(), new SessionLifecycle(Microsoft.Extensions.Logging.Abstractions.NullLogger<SessionLifecycle>.Instance), Microsoft.Extensions.Logging.Abstractions.NullLogger<TokenService>.Instance, Mock.Of<ISessionService>());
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
}
