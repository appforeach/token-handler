using AppForeach.TokenExchange.Options;
using System.Text.Json;
using AppForeach.TokenExchange.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenExchange.Services;

/// <summary>
/// Implementation of token exchange service using RFC 8693 Token Exchange.
/// Client credentials, authority and audience mapping come from <see cref="TokenExchangeOptions"/>.
/// </summary>
public class TokenExchangeService : ITokenExchangeService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<TokenExchangeService> _logger;
    private readonly TokenExchangeOptions _tokenExchangeOptions;

    public TokenExchangeService(
        IHttpClientFactory httpClientFactory,
        ILogger<TokenExchangeService> logger,
        IOptions<TokenExchangeOptions> tokenExchangeOptions)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _tokenExchangeOptions = tokenExchangeOptions.Value;
    }

    /// <inheritdoc />
    public async Task<TokenExchangeResult> ExchangeForResourceAsync(
        string subjectToken,
        string resourceUrl,
        IEnumerable<string>? scopes = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subjectToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceUrl);

        // On Linux/macOS "/some/path" parses as an absolute file:// URI, so also require an http(s) scheme.
        if (!Uri.TryCreate(resourceUrl, UriKind.Absolute, out var resourceUri)
            || (resourceUri.Scheme != Uri.UriSchemeHttp && resourceUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("Resource URL must be an absolute URL.", nameof(resourceUrl));
        }

        var audience = ResolveAudience(resourceUri) ?? ExtractAudienceFromResourceUrl(resourceUrl);
        var defaultScope = $"{audience}-audience";

        _logger.LogDebug("Token exchange audience for {ResourceUrl}: {Audience}", resourceUrl, audience);

        var request = new TokenExchangeRequest
        {
            SubjectToken = subjectToken,
            Resource = resourceUrl,
            Audience = audience,
            Scopes = scopes ?? new[] { defaultScope }
        };

        return await ExecuteTokenExchangeAsync(request, cancellationToken);
    }

    /// <summary>
    /// Looks the resource up in <see cref="TokenExchangeOptions.Audiences"/>; <c>null</c> when no base URL covers it.
    /// </summary>
    private string? ResolveAudience(Uri resourceUri)
    {
        foreach (var (audience, baseUrls) in _tokenExchangeOptions.Audiences)
        {
            foreach (var baseUrl in baseUrls)
            {
                if (Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri) && baseUri.IsBaseOf(resourceUri))
                {
                    return audience;
                }
            }
        }

        return null;
    }

    private string ExtractAudienceFromResourceUrl(string resourceUrl)
    {
        // Fallback for URLs not listed in TokenExchangeOptions.Audiences
        try
        {
            var uri = new Uri(resourceUrl);

            //TODO: extract to configuration based mapping if needed, for now we will use a simple heuristic
            if (uri.AbsoluteUri.Contains("http://localhost:5149", StringComparison.OrdinalIgnoreCase))
                return "api";

            if (uri.AbsoluteUri.Contains("https://localhost:7200", StringComparison.OrdinalIgnoreCase))
                return "internalapi";

            return "api";
        }
        catch (UriFormatException ex)
        {
            _logger.LogWarning(ex, "Failed to parse resource URL for audience extraction: {ResourceUrl}", resourceUrl);
            return resourceUrl; // Fallback to using the whole URL if parsing fails
        }
    }

    /// <inheritdoc />
    public async Task<TokenExchangeResult> ExchangeForAudienceAsync(
        string subjectToken,
        string audience,
        IEnumerable<string>? scopes = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subjectToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(audience);

        var request = new TokenExchangeRequest
        {
            SubjectToken = subjectToken,
            Audience = audience,
            Scopes = scopes
        };

        return await ExecuteTokenExchangeAsync(request, cancellationToken);
    }

    private async Task<TokenExchangeResult> ExecuteTokenExchangeAsync(
        TokenExchangeRequest request,
        CancellationToken cancellationToken)
    {
        var tokenEndpoint = GetTokenEndpoint();

        if (string.IsNullOrEmpty(tokenEndpoint))
        {
            _logger.LogError("Token endpoint is not configured: set TokenExchangeOptions.Authority or TokenEndpoint");
            return TokenExchangeResult.Failure("configuration_error", "Token endpoint not available");
        }

        var clientId = _tokenExchangeOptions.ClientId;
        var clientSecret = _tokenExchangeOptions.ClientSecret;

        if (string.IsNullOrEmpty(clientId))
        {
            _logger.LogError("ClientId is not configured in TokenExchangeOptions");
            return TokenExchangeResult.Failure("configuration_error", "ClientId is not configured");
        }

        if (string.IsNullOrEmpty(clientSecret))
        {
            _logger.LogError("ClientSecret is not configured in TokenExchangeOptions");
            return TokenExchangeResult.Failure("configuration_error", "ClientSecret is not configured");
        }

        try
        {
            var httpClient = _httpClientFactory.CreateClient(TokenExchangeConfigurationExtensions.TokenExchangeHttpClientName);

            var requestBody = BuildTokenExchangeRequestBody(request, clientId, clientSecret);

            _logger.LogDebug("Executing token exchange request to {TokenEndpoint}", tokenEndpoint);

            var response = await httpClient.PostAsync(
                tokenEndpoint,
                new FormUrlEncodedContent(requestBody),
                cancellationToken);

            var content = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Token exchange failed with status {StatusCode}: {Content}",
                    response.StatusCode, content);

                var errorResponse = JsonSerializer.Deserialize<TokenExchangeResponse>(content);
                return TokenExchangeResult.Failure(
                    errorResponse?.Error ?? "token_exchange_failed",
                    errorResponse?.ErrorDescription ?? $"HTTP {response.StatusCode}");
            }

            var tokenResponse = JsonSerializer.Deserialize<TokenExchangeResponse>(content);

            if (tokenResponse is null || string.IsNullOrEmpty(tokenResponse.AccessToken))
            {
                _logger.LogError("Token exchange response did not contain an access token");
                return TokenExchangeResult.Failure("invalid_response", "No access token in response");
            }

            _logger.LogInformation("Token exchange completed successfully");
            return TokenExchangeResult.Success(tokenResponse);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "HTTP error during token exchange");
            return TokenExchangeResult.Failure("http_error", ex.Message);
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Failed to parse token exchange response");
            return TokenExchangeResult.Failure("parse_error", "Invalid JSON response from token endpoint");
        }
    }

    private Dictionary<string, string> BuildTokenExchangeRequestBody(
        TokenExchangeRequest request,
        string clientId,
        string clientSecret)
    {
        var body = new Dictionary<string, string>
        {
            ["grant_type"] = TokenExchangeConstants.GrantType,
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
            ["subject_token"] = request.SubjectToken,
            ["subject_token_type"] = request.SubjectTokenType,
            ["requested_token_type"] = request.RequestedTokenType
        };

        // Add resource (for resource-based exchange) TODO: figure out this
        if (!string.IsNullOrEmpty(request.Resource))
        {
            body["resource"] = request.Resource;
        }

        // Add audience (for audience-based exchange)
        if (!string.IsNullOrEmpty(request.Audience))
        {
            body["audience"] = request.Audience;
        }

        // Add scopes if specified
        if (request.Scopes?.Any() == true)
        {
            body["scope"] = string.Join(" ", request.Scopes);
        }

        return body;
    }

    private string? GetTokenEndpoint()
    {
        if (!string.IsNullOrEmpty(_tokenExchangeOptions.TokenEndpoint))
        {
            return _tokenExchangeOptions.TokenEndpoint;
        }

        // Keycloak's token endpoint layout, shared with the token handler's refresh operation.
        if (!string.IsNullOrEmpty(_tokenExchangeOptions.Authority))
        {
            return $"{_tokenExchangeOptions.Authority.TrimEnd('/')}/protocol/openid-connect/token";
        }

        return null;
    }
}
