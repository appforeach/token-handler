using AppForeach.TokenHandler.Authentication;
using AppForeach.TokenHandler.Configuration;
using AppForeach.TokenHandler.Logging;
using AppForeach.TokenHandler.Tokens;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Text.Json;

namespace AppForeach.TokenHandler.Keycloak;

public interface IKeycloakClient
{
    /// <summary>Exchanges a refresh token for the provider response, or returns null on rejection or missing access token.</summary>
    Task<OAuthTokenResponse?> RefreshAsync(string refreshToken, CancellationToken cancellationToken);

    /// <summary>Returns true if Keycloak accepts revocation, or false on rejection or HTTP request failure.</summary>
    Task<bool> RevokeRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken);
}

internal sealed class KeycloakClient(
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<OpenIdConnectOptions> oidcOptions,
    ILogger<KeycloakClient> logger) : IKeycloakClient
{
    public async Task<OAuthTokenResponse?> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {
        var oidc = oidcOptions.Get(TokenHandlerDefaults.OidcScheme);
        var tokenEndpoint = $"{oidc.Authority!.TrimEnd('/')}/protocol/openid-connect/token";

        using var request = new HttpRequestMessage(HttpMethod.Post, tokenEndpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken,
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

        return refreshedToken;
    }

    public async Task<bool> RevokeRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken)
    {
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
