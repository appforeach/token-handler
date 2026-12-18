using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Models;
using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Services.Date_Time_Provider;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;

namespace AppForeach.TokenHandler.Services;

public sealed class TokenService(
    ITokenStorageService tokenStorageService,
    IHttpClientFactory httpClientFactory,
    IOptions<TokenHandlerOptions> options,
    IOptionsMonitor<OpenIdConnectOptions> oidcOptions,
    IDateTimeProvider dateTimeProvider) : ITokenService
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly TokenHandlerOptions _tokenHandlerOptions = options.Value;
    private readonly JwtSecurityTokenHandler _tokenHandler = new();

    public async Task<string?> GetAccessToken(string sessionId, CancellationToken cancellationToken = default)
    {
        var tokenResponse = await tokenStorageService.GetAsync(sessionId, cancellationToken);
        if (tokenResponse is null)
        {
            return null;
        }

        var currentTokenResponse = await RefreshTokenIfNeededAsync(sessionId, tokenResponse, cancellationToken);
        return string.IsNullOrWhiteSpace(currentTokenResponse?.AccessToken) ? null : currentTokenResponse.AccessToken;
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

        var oidc = oidcOptions.Get("oidc");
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

        return new OpenIdConnectMessage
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
    }

    public async Task<bool> RevokeRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(refreshToken);

        var oidc = oidcOptions.Get("oidc");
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
                await tokenStorageService.StoreAsync(sessionId, refreshedToken, cancellationToken);
                return refreshedToken;
            }

            return null;
        }

        return tokenResponse;
    }
}
