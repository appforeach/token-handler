using AppForeach.TokenExchange.Options;
using AppForeach.TokenExchange.Extensions;
using AppForeach.TokenExchange.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Net.Http.Headers;
using Yarp.ReverseProxy.Transforms;

namespace AppForeach.TokenExchange.Yarp;

/// <summary>
/// YARP request transform that exchanges the incoming bearer token for one meant for the proxy destination
/// (<see cref="RequestTransformContext.DestinationPrefix"/>) before the request is forwarded.
/// Registered for every route by <c>AddTokenExchangeTransform</c>.
/// </summary>
public class TokenExchangeTransform : RequestTransform
{
    private const string BearerPrefix = "Bearer ";

    private readonly ILogger<TokenExchangeTransform> _logger;
    private readonly ITokenExchangeService _tokenExchangeService;
    private readonly IOptions<TokenExchangeOptions> _tokenExchangeOptions;

    public TokenExchangeTransform(
        ITokenExchangeService tokenExchangeService,
        ILogger<TokenExchangeTransform> logger,
        IOptions<TokenExchangeOptions> tokenExchangeOptions)
    {
        _tokenExchangeService = tokenExchangeService;
        _logger = logger;
        _tokenExchangeOptions = tokenExchangeOptions;
    }

    public override async ValueTask ApplyAsync(RequestTransformContext context)
    {
        // Disabled: the proxied request keeps the incoming Authorization header
        // (in a BFF, the session's access token put there by the token handler).
        if (!_tokenExchangeOptions.Value.Enabled)
        {
            return;
        }

        var authHeader = context.HttpContext.Request.Headers.Authorization.FirstOrDefault();

        if (string.IsNullOrEmpty(authHeader) || !authHeader.StartsWith(BearerPrefix))
        {
            return;
        }

        var subjectToken = authHeader.Substring(BearerPrefix.Length);
        var resourceUrl = context.DestinationPrefix;

        try
        {
            var newToken = await ExchangeTokenAsync(resourceUrl, subjectToken, context.CancellationToken);

            if (!string.IsNullOrEmpty(newToken))
            {
                context.ProxyRequest.Headers.Authorization =
                    new AuthenticationHeaderValue("Bearer", newToken);
                _logger.LogInformation("Token exchanged successfully");
            }
        }
        // Rethrow only when the proxied request itself was cancelled. An HttpClient timeout also throws
        // TaskCanceledException without that token being cancelled; treat it like any other failed exchange.
        catch (Exception ex) when (ex is not OperationCanceledException || !context.CancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Token exchange failed");
            // The original token is forwarded; the destination decides whether it accepts it.
        }
    }

    private async Task<string?> ExchangeTokenAsync(string resourceUrl, string subjectToken, CancellationToken cancellationToken)
    {
        var result = await _tokenExchangeService.ExchangeForResourceAsync(subjectToken, resourceUrl, null, cancellationToken);

        return result.IsSuccess ? result.AccessToken : null;
    }
}
