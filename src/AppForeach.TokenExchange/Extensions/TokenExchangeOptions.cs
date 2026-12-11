namespace AppForeach.TokenExchange.Extensions;

/// <summary>
/// Settings for RFC 8693 token exchange, bound from the <see cref="SectionName"/> configuration section.
/// </summary>
public class TokenExchangeOptions
{
    public const string SectionName = "TokenExchange";

    /// <summary>
    /// When <c>false</c>, outgoing requests carry the incoming access token unchanged (pass-through)
    /// instead of one exchanged for the downstream audience. The downstream API must then accept
    /// that token's audience, e.g. by having the BFF request the API's audience scope at login.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// The issuer the exchange is requested from, e.g. <c>http://localhost:8080/realms/poc</c>.
    /// The token endpoint is derived from it unless <see cref="TokenEndpoint"/> is set.
    /// </summary>
    public string Authority { get; set; } = string.Empty;

    /// <summary>
    /// The client that requests the exchange. It must be allowed to exchange tokens
    /// (in Keycloak: the client attribute <c>standard.token.exchange.enabled</c>).
    /// </summary>
    public string ClientId { get; set; } = string.Empty;

    /// <summary>
    /// The secret of <see cref="ClientId"/>.
    /// </summary>
    public string ClientSecret { get; set; } = string.Empty;

    /// <summary>
    /// Optional token endpoint. When empty, <c>{Authority}/protocol/openid-connect/token</c> (Keycloak's layout) is used.
    /// </summary>
    public string? TokenEndpoint { get; set; }

    /// <summary>
    /// The audience (Keycloak client id) to request for each downstream service, keyed by audience, with the
    /// base URLs that service is reached at, e.g. <c>"internalapi": ["http://internalapi:8080", "https://localhost:7200"]</c>.
    /// A resource URL under one of these base URLs gets that audience. Keyed by audience because configuration
    /// keys cannot contain ':'. URLs not listed fall back to a built-in localhost heuristic.
    /// </summary>
    public Dictionary<string, List<string>> Audiences { get; set; } = new();
}
