using AppForeach.TokenHandler.Logging;
using AppForeach.TokenHandler.Authentication;
using AppForeach.TokenHandler.Configuration;
using AppForeach.TokenHandler.Sessions;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;

namespace AppForeach.TokenHandler.Tokens;

public interface ITokenService
{
    /// <summary>Gets the stored session access token.</summary>
    /// <returns>The access token, or <see langword="null"/> when the session is missing, expired, or has no access token.</returns>
    Task<string?> GetAccessToken(string sessionId, CancellationToken cancellationToken = default);

    /// <summary>Determines whether the access token is within the configured refresh window.</summary>
    bool ShouldRefresh(OpenIdConnectMessage tokenResponse);

    /// <summary>Exchanges the refresh token for a new token response.</summary>
    /// <returns>The refreshed response, or <see langword="null"/> when no refresh token exists or the exchange fails.</returns>
    /// <remarks>Cancellation is propagated to the token endpoint request.</remarks>
    Task<OpenIdConnectMessage?> RefreshAsync(OpenIdConnectMessage tokenResponse, CancellationToken cancellationToken = default);

    /// <summary>Asks the identity provider to revoke a refresh token.</summary>
    /// <returns><see langword="true"/> if the identity provider accepts the request; otherwise, <see langword="false"/>.</returns>
    /// <remarks>HTTP and network failures return <see langword="false"/>. Cancellation is propagated.</remarks>
    Task<bool> RevokeRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default);
}

public sealed class TokenService(
    ITokenStorageService tokenStorageService,
    IHttpClientFactory httpClientFactory,
    IOptions<TokenHandlerOptions> tokenHandlerOptions,
    IOptionsMonitor<OpenIdConnectOptions> oidcOptions,
    IDateTimeProvider dateTimeProvider,
    ISessionLockService sessionLocks,
    SessionLifecycle sessionLifecycle,
    ILogger<TokenService> logger,
    ISessionService sessionService) : ITokenService
{

    public async Task<string?> GetAccessToken(string sessionId, CancellationToken cancellationToken = default)
    {
        await using var sessionLock = await sessionLocks.TryAcquireLockAsync(sessionId, cancellationToken);
        if (sessionLock is null)
            return null;

        var lockToken = sessionLock.CancellationToken;
        var tokenResponse = await tokenStorageService.GetAsync(sessionId, lockToken);
        lockToken.ThrowIfCancellationRequested();
        if (tokenResponse is null)
            return null;
        if (await ExpireIfNeededAsync(sessionId, tokenResponse, lockToken))
            return null;

        lockToken.ThrowIfCancellationRequested();
        return string.IsNullOrWhiteSpace(tokenResponse.AccessToken) ? null : tokenResponse.AccessToken;
    }

    private async Task<bool> ExpireIfNeededAsync(string sessionId, OpenIdConnectMessage tokens, CancellationToken cancellationToken)
    {
        if (!SessionLifecycle.IsExpired(tokens, tokenHandlerOptions.Value.RefreshTokenOptions.AbsoluteExpirationInMinutes, dateTimeProvider.GetUtcNow()))
            return false;

        await sessionLifecycle.ExpireAsync(sessionId, tokens, this, sessionService, cancellationToken);
        return true;
    }

    public bool ShouldRefresh(OpenIdConnectMessage tokenResponse)
    {
        ArgumentNullException.ThrowIfNull(tokenResponse);

        if (string.IsNullOrWhiteSpace(tokenResponse.AccessToken))
        {
            return false;
        }

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(tokenResponse.AccessToken);
        return jwt.ValidTo <= dateTimeProvider.GetUtcNow()
            .Add(tokenHandlerOptions.Value.AccessTokenOptions.RefreshBeforeExpirationInMinutes).UtcDateTime;
    }

    public async Task<OpenIdConnectMessage?> RefreshAsync(OpenIdConnectMessage tokenResponse, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tokenResponse);

        if (string.IsNullOrWhiteSpace(tokenResponse.RefreshToken))
        {
            logger.LogError(TokenHandlerEventIds.TokenRefreshFailed, "Cannot refresh the access token without a refresh token.");
            return null;
        }

        var oidc = oidcOptions.Get(TokenHandlerDefaults.OidcScheme);
        var tokenEndpoint = $"{oidc.Authority!.TrimEnd('/')}/protocol/openid-connect/token";

        using var request = new HttpRequestMessage(HttpMethod.Post, tokenEndpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = tokenResponse.RefreshToken,
                ["client_id"] = oidc.ClientId!,
                ["client_secret"] = oidc.ClientSecret!
            })
        };

        var httpClient = httpClientFactory.CreateClient(TokenHandlerExtensions.TokenHandlerHttpClientName);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogError(TokenHandlerEventIds.TokenRefreshFailed, "The provider rejected the refresh request with HTTP {StatusCode}.", (int)response.StatusCode);
            return null;
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        var refreshedToken = JsonSerializer.Deserialize<OAuthTokenResponse>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        });
        if (refreshedToken is null || string.IsNullOrWhiteSpace(refreshedToken.AccessToken))
        {
            logger.LogError(TokenHandlerEventIds.TokenRefreshFailed, "The refresh response omitted the access token. HTTP status: {StatusCode}.", (int)response.StatusCode);
            return null;
        }

        refreshedToken.ExpiresAt = dateTimeProvider.GetUtcNow().AddSeconds(refreshedToken.ExpiresIn);

        if (string.IsNullOrWhiteSpace(refreshedToken.RefreshToken) || string.IsNullOrWhiteSpace(refreshedToken.IdToken))
            logger.LogDebug(TokenHandlerEventIds.RefreshDecision, "Retained credentials omitted by provider.");

        var result = new OpenIdConnectMessage
        {
            AccessToken = refreshedToken.AccessToken,
            RefreshToken = string.IsNullOrWhiteSpace(refreshedToken.RefreshToken) ? tokenResponse.RefreshToken : refreshedToken.RefreshToken,
            IdToken = string.IsNullOrWhiteSpace(refreshedToken.IdToken) ? tokenResponse.IdToken : refreshedToken.IdToken,
            TokenType = string.IsNullOrWhiteSpace(refreshedToken.TokenType) ? tokenResponse.TokenType : refreshedToken.TokenType,
            Scope = string.IsNullOrWhiteSpace(refreshedToken.Scope) ? tokenResponse.Scope : refreshedToken.Scope,
            ExpiresIn = refreshedToken.ExpiresIn > 0
                ? refreshedToken.ExpiresIn.ToString(CultureInfo.InvariantCulture)
                : tokenResponse.ExpiresIn
        };
        SessionLifecycle.PreserveExpiration(tokenResponse, result);
        return result;
    }

    public async Task<bool> RevokeRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(refreshToken);

        var oidc = oidcOptions.Get(TokenHandlerDefaults.OidcScheme);
        var revocationEndpoint = $"{oidc.Authority!.TrimEnd('/')}/protocol/openid-connect/revoke";

        using var request = new HttpRequestMessage(HttpMethod.Post, revocationEndpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["token"] = refreshToken,
                ["token_type_hint"] = "refresh_token",
                ["client_id"] = oidc.ClientId!,
                ["client_secret"] = oidc.ClientSecret!
            })
        };

        try
        {
            var httpClient = httpClientFactory.CreateClient(TokenHandlerExtensions.TokenHandlerHttpClientName);
            using var response = await httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                logger.LogError(TokenHandlerEventIds.RevocationFailed, "The provider rejected token revocation with HTTP {StatusCode}.", (int)response.StatusCode);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException ex)
        {
            logger.LogError(TokenHandlerEventIds.RevocationFailed, ex, "Revocation request failed. HTTP status: {StatusCode}", (int?)ex.StatusCode);
            return false;
        }
    }
}

