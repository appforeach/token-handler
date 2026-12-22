using AppForeach.TokenHandler.Authentication;
using AppForeach.TokenHandler.Configuration.Extensions;
using AppForeach.TokenHandler.Configuration.Options;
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
    /// <summary>Gets the session access token, refreshing and storing it when it is within the configured refresh window.</summary>
    /// <returns>The access token, or <see langword="null"/> when the session is missing or refresh fails.</returns>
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
    IOptions<TokenHandlerOptions> options,
    IOptionsMonitor<OpenIdConnectOptions> oidcOptions,
    IDateTimeProvider dateTimeProvider,
    ISessionLockService sessionLocks,
    ISessionService? sessionService = null,
    ILogger<TokenService>? logger = null) : ITokenService
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly TokenHandlerOptions _tokenHandlerOptions = options.Value;
    private readonly JwtSecurityTokenHandler _tokenHandler = new();

    public async Task<string?> GetAccessToken(string sessionId, CancellationToken cancellationToken = default)
    {
        await using var sessionLock = await sessionLocks.AcquireLockAsync(sessionId, cancellationToken);
        var lockToken = sessionLock.CancellationToken;
        var tokenResponse = await tokenStorageService.GetAsync(sessionId, lockToken);
        lockToken.ThrowIfCancellationRequested();
        if (tokenResponse is null || await ExpireIfNeededAsync(sessionId, tokenResponse, lockToken))
            return null;

        var currentTokenResponse = await RefreshTokenIfNeededAsync(sessionId, tokenResponse, lockToken);
        if (currentTokenResponse is null || await ExpireIfNeededAsync(sessionId, currentTokenResponse, lockToken))
            return null;

        lockToken.ThrowIfCancellationRequested();
        return string.IsNullOrWhiteSpace(currentTokenResponse.AccessToken) ? null : currentTokenResponse.AccessToken;
    }

    private async Task<bool> ExpireIfNeededAsync(string sessionId, OpenIdConnectMessage tokens, CancellationToken cancellationToken)
    {
        if (!SessionLifecycle.IsExpired(tokens, _tokenHandlerOptions.RefreshTokenOptions.AbsoluteExpirationInMinutes, dateTimeProvider.GetUtcNow()))
            return false;

        await SessionLifecycle.ExpireAsync(sessionId, tokens, this, sessionService, tokenStorageService, logger, cancellationToken);
        return true;
    }

    public bool ShouldRefresh(OpenIdConnectMessage tokenResponse)
    {
        ArgumentNullException.ThrowIfNull(tokenResponse);

        if (string.IsNullOrWhiteSpace(tokenResponse.AccessToken))
        {
            return false;
        }

        var jwt = _tokenHandler.ReadJwtToken(tokenResponse.AccessToken);
        return jwt.ValidTo <= dateTimeProvider.GetUtcNow()
            .Add(_tokenHandlerOptions.AccessTokenOptions.RefreshBeforeExpirationInMinutes).UtcDateTime;
    }

    public async Task<OpenIdConnectMessage?> RefreshAsync(OpenIdConnectMessage tokenResponse, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tokenResponse);

        if (string.IsNullOrWhiteSpace(tokenResponse.RefreshToken))
        {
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

        var httpClient = httpClientFactory.CreateClient(ConfigurationExtensions.TokenHandlerHttpClientName);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        var refreshedToken = JsonSerializer.Deserialize<OAuthTokenResponse>(json, SerializerOptions);
        if (refreshedToken is null || string.IsNullOrWhiteSpace(refreshedToken.AccessToken))
        {
            return null;
        }

        refreshedToken.ExpiresAt = dateTimeProvider.GetUtcNow().AddSeconds(refreshedToken.ExpiresIn);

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
            var httpClient = httpClientFactory.CreateClient(ConfigurationExtensions.TokenHandlerHttpClientName);
            using var response = await httpClient.SendAsync(request, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    // TODO: Decide whether to remove this request-time refresh method when hot access-token refresh is introduced.
    private async Task<OpenIdConnectMessage?> RefreshTokenIfNeededAsync(string sessionId, OpenIdConnectMessage tokenResponse, CancellationToken cancellationToken)
    {
        if (ShouldRefresh(tokenResponse))
        {
            var refreshedToken = await RefreshAsync(tokenResponse, cancellationToken);
            if (refreshedToken is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await ExpireIfNeededAsync(sessionId, refreshedToken, cancellationToken))
                    return null;

                await tokenStorageService.StoreAsync(sessionId, refreshedToken, cancellationToken);
                return refreshedToken;
            }

            await ExpireIfNeededAsync(sessionId, tokenResponse, cancellationToken);
            return null;
        }

        return tokenResponse;
    }
}

