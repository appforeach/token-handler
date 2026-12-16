using AppForeach.TokenHandler.Extensions;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Services;

/// <summary>
/// Posts to <c>{Authority}/protocol/openid-connect/revoke</c> (Keycloak's revocation endpoint) with the client
/// credentials of the <c>oidc</c> scheme, through the <see cref="ConfigurationExtensions.TokenHandlerHttpClientName"/> client.
/// </summary>
public class TokenRevocationService : ITokenRevocationService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IOptionsMonitor<OpenIdConnectOptions> _oidcOptions;

    public TokenRevocationService(IHttpClientFactory httpClientFactory, IOptionsMonitor<OpenIdConnectOptions> oidcOptions)
    {
        _httpClientFactory = httpClientFactory;
        _oidcOptions = oidcOptions;
    }

    public async Task<bool> RevokeRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(refreshToken);

        var oidcOptions = _oidcOptions.Get("oidc");
        var revocationEndpoint = $"{oidcOptions.Authority!.TrimEnd('/')}/protocol/openid-connect/revoke";

        using var request = new HttpRequestMessage(HttpMethod.Post, revocationEndpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["token"] = refreshToken,
                ["token_type_hint"] = "refresh_token",
                ["client_id"] = oidcOptions.ClientId!,
                ["client_secret"] = oidcOptions.ClientSecret!
            })
        };

        try
        {
            var httpClient = _httpClientFactory.CreateClient(ConfigurationExtensions.TokenHandlerHttpClientName);
            using var response = await httpClient.SendAsync(request, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }
}
