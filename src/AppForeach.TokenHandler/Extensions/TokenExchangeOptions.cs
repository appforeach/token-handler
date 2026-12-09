namespace AppForeach.TokenHandler.Extensions;

/// <summary>
/// Settings for RFC 8693 token exchange, bound from the <see cref="SectionName"/> configuration section.
/// </summary>
public class TokenExchangeOptions
{
    public const string SectionName = "TokenExchange";

    /// <summary>
    /// When <c>false</c>, outgoing requests carry the incoming access token unchanged (pass-through)
    /// instead of one exchanged for the downstream audience. The downstream API must then accept
    /// that token's audience, e.g. by having the BFF request the API's audience scope at login
    /// (<see cref="TokenHandlerOptions.AdditionalScopes"/>).
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// The audience (Keycloak client id) to request for each downstream service, keyed by audience, with the
    /// base URLs that service is reached at, e.g. <c>"internalapi": ["http://internalapi:8080", "https://localhost:7200"]</c>.
    /// A resource URL under one of these base URLs gets that audience. Keyed by audience because configuration
    /// keys cannot contain ':'. URLs not listed fall back to a built-in localhost heuristic.
    /// </summary>
    public Dictionary<string, List<string>> Audiences { get; set; } = new();
}
