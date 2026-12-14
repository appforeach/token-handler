using AppForeach.TokenHandler.Options;
using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Models;
using AppForeach.TokenHandler.Services.Date_Time_Provider;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;

namespace AppForeach.TokenHandler.Services;

public class TokenRefreshService : ITokenRefreshService
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly TokenHandlerOptions _tokenHandlerOptions;
    private readonly IOptionsMonitor<OpenIdConnectOptions> _oidcOptions;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly JwtSecurityTokenHandler _tokenHandler = new();

    public TokenRefreshService(
        IHttpClientFactory httpClientFactory,
        IOptions<TokenHandlerOptions> options,
        IOptionsMonitor<OpenIdConnectOptions> oidcOptions,
        IDateTimeProvider dateTimeProvider)
    {
        _httpClientFactory = httpClientFactory;
        _tokenHandlerOptions = options.Value;
        _oidcOptions = oidcOptions;
        _dateTimeProvider = dateTimeProvider;
    }

    public bool ShouldRefresh(OpenIdConnectMessage tokenResponse)
    {
        ArgumentNullException.ThrowIfNull(tokenResponse);

        if (string.IsNullOrWhiteSpace(tokenResponse.AccessToken))
        {
            return false;
        }

        var jwt = _tokenHandler.ReadJwtToken(tokenResponse.AccessToken);
        return jwt.ValidTo <= _dateTimeProvider.GetUtcNow()
            .Add(_tokenHandlerOptions.AccessTokenOptions.RefreshBeforeExpirationInMinutes).UtcDateTime;
    }

    public async Task<OpenIdConnectMessage?> RefreshAsync(OpenIdConnectMessage tokenResponse, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tokenResponse);

        if (string.IsNullOrWhiteSpace(tokenResponse.RefreshToken))
        {
            return null;
        }

        var oidcOptions = _oidcOptions.Get("oidc");
        var tokenEndpoint = $"{oidcOptions.Authority!.TrimEnd('/')}/protocol/openid-connect/token";

        var request = new HttpRequestMessage(HttpMethod.Post, tokenEndpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = tokenResponse.RefreshToken,
                ["client_id"] = oidcOptions.ClientId!,
                ["client_secret"] = oidcOptions.ClientSecret!
            })
        };

        var httpClient = _httpClientFactory.CreateClient(ConfigurationExtensions.TokenHandlerHttpClientName);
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

        refreshedToken.ExpiresAt = _dateTimeProvider.GetUtcNow().AddSeconds(refreshedToken.ExpiresIn);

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

}
