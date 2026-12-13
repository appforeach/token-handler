using AppForeach.TokenExchange.Options;
using AppForeach.TokenExchange.Extensions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using System.Net.Http.Headers;

namespace AppForeach.TokenExchange.Services;
public class TokenExchangeDelegatingHandler : DelegatingHandler
{
    private readonly ITokenExchangeService _tokenExchangeService;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly IOptions<TokenExchangeOptions> _options;

    public TokenExchangeDelegatingHandler(
        ITokenExchangeService tokenExchangeService,
        IHttpContextAccessor httpContextAccessor,
        IOptions<TokenExchangeOptions> options)
    {
        _tokenExchangeService = tokenExchangeService;
        _httpContextAccessor = httpContextAccessor;
        _options = options;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var incomingToken = _httpContextAccessor.HttpContext?.Request.Headers.Authorization
           .ToString().Replace("Bearer ", "", StringComparison.OrdinalIgnoreCase);

        if (!string.IsNullOrEmpty(incomingToken) && request.RequestUri is not null)
        {
            var outgoingToken = incomingToken;

            if (_options.Value.Enabled)
            {
                var exchangedToken = await _tokenExchangeService.ExchangeForResourceAsync(
                    incomingToken,
                    request.RequestUri.ToString(),
                    null,
                    cancellationToken);

                outgoingToken = exchangedToken.AccessToken;
            }

            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", outgoingToken);
        }

        return await base.SendAsync(request, cancellationToken);
    }
}
