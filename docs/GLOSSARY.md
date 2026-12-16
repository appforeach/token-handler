# Glossary

Terms as used in this repository. Where a term maps to code, the type or file is given.

## Pattern and architecture

**Token Handler** — The pattern (and this library) in which the browser never sees OAuth tokens. The server keeps them and attaches them to outgoing requests. Entry point: `AddTokenHandler` / `UseTokenHandler` in `ConfigurationExtensions.cs`.

**Token handler endpoints** — The BFF's own HTTP endpoints: `/TokenHandler/authorize` (starts the OIDC login), `/TokenHandler/logout` (POST only) and `/TokenHandler/userinfo` (placeholder). Mapped by `UseTokenHandler`; prefix and paths in `TokenHandlerOptions.EndpointOptions` (`TokenHandlerEndpointOptions`), handlers in `TokenHandlerEndpoints`. They replaced `TokenHandlerController`, which is kept as `LegacyTokenHandlerController` and no longer routed.

**Token revocation** — Asking Keycloak to invalidate a token before it expires (RFC 7009, `{Authority}/protocol/openid-connect/revoke`). Logout revokes the session's refresh token through `ITokenRevocationService` (`TokenRevocationService`), best effort; in Keycloak this also ends the user's session. Access tokens are not revoked: APIs validate them locally.

**Post-logout redirect URI** — Where the browser ends up after logout (`TokenHandlerOptions.PostLogoutRedirectUri`, default `/`): a local path or an absolute http(s) URL such as the SPA's origin. Set at registration, never taken from the request. Not the OIDC signed-out callback (`/signout-callback-oidc`), which Keycloak returns to first.

**`TokenHandlerSession` scheme** — The authentication scheme `AddTokenHandler` registers for the token handler session itself (`TokenHandlerSessionDefaults.AuthenticationScheme`): a request is authenticated when the session id from the configured cookie is in token storage, and a challenge answers 401 instead of redirecting to Keycloak. Authorization Bearer values are access tokens, not session IDs. The principal carries the session ID and the claims of the session's stored ID token (name `preferred_username`, roles `roles`). `/TokenHandler/userinfo` requires it. Not the same as the ASP.NET auth cookie (`Cookies` scheme) that the OIDC login also sets.

**BFF (Backend for Frontend)** — A server-side component that sits between the browser and the APIs and owns authentication for the frontend. In the samples this is `Poc.Yarp`.

**Session ID** — A random GUID generated in the OIDC `OnTokenValidated` event. It is the cache key for a user's tokens and the only credential the browser holds.

**Session cookie** — The cookie carrying the session ID (`TokenHandlerOptions.AuthenticationCookieName`, default `session-id`). Its attributes are configured by `TokenHandlerOptions.CookieOptions`, which defaults to HttpOnly, Secure, and SameSite=Lax. It is not a token or the ASP.NET Core auth cookie.

**Header substitution** — Replacing the request's `Authorization` header with the real access token looked up from the session cookie. Done by `AuthenticationHeaderSubstitutionMiddleware`. A Bearer header without a session cookie is passed through and is not treated as a session ID.

**Session index** — A JSON set of all active session IDs stored in `IDistributedCache` under `token-handler:sessions`. It exists because `HybridCache` cannot enumerate keys; the background refresher iterates it. See `TokenStorageService`.

**Hybrid cache** — `Microsoft.Extensions.Caching.Hybrid.HybridCache`: an in-process L1 cache backed by a distributed L2 (Redis here). Tokens are stored through it, keyed by session ID.

**Expiring-tokens refresh** — Proactive refresh of tokens that are close to expiry, independent of user requests. Logic in `ExpiringTokensRefreshService`, scheduled by `ExpiringTokensRefreshWorker`.

**Refresh window** — How long before expiry a token counts as "expiring" (`RefreshBeforeExpirationInMinutes`, default 5 minutes). Used by both the middleware and the worker via `ITokenRefreshService.ShouldRefresh`.

**Polling interval** — How often the worker scans the session index (`PollingIntervalInMinutes`, default 1 minute).

## OAuth / OpenID Connect

**Authority** — The base URL of the identity provider's realm, e.g. `http://localhost:8080/realms/poc`. The token endpoint is derived as `{Authority}/protocol/openid-connect/token`.

**Realm** — A Keycloak tenant that holds users, clients and scopes. This repo uses the realm `poc` (`.keycloak/realms/poc-realm.json`).

**Client** — An application registered in Keycloak. Realm clients: `bff` (used by Poc.Yarp), `api`, `internalapi`, `account`.

**Client secret** — The confidential credential of a client, sent when redeeming a code, refreshing a token or exchanging a token. The `your-client-secret-here` value is a placeholder only.

**OIDC scheme (`"oidc"`)** — The name of the ASP.NET Core `OpenIdConnect` authentication scheme registered by `AddTokenHandler` for the BFF login. Token exchange does not use it; it has its own client settings in `TokenExchangeOptions`.

**OIDC options** — Authority, client credentials, scopes, and callback paths configured by `TokenHandlerOptions.ConfigureOidcOptions`, an `Action<OpenIdConnectOptions>` applied to the named `"oidc"` options used by the BFF and token refresh worker. Authority, client ID, and client secret are required.

**Authorization code flow** — The login flow used by the BFF: browser redirected to Keycloak, code returned to the callback (`/signin-oidc`), code redeemed for tokens server-side.

**Access token** — Short-lived JWT presented to APIs. Its `exp` claim drives `ShouldRefresh`.

**Refresh token** — Long-lived credential used to obtain a new access token without user interaction (`grant_type=refresh_token`, `TokenRefreshService`).

**ID token** — JWT describing the signed-in user. Kept alongside the access and refresh tokens.

**Audience (`aud`)** — The API a token is intended for. APIs validate it (`Poc.Api` requires `api`). Token exchange changes the audience.

**Client credentials** — Machine-to-machine grant with no user (`grant_type=client_credentials`). Used by `Poc.BackgroundWorker`; unrelated to the session cache.

## Token exchange

**Token exchange (RFC 8693)** — Swapping a token you hold for a new token with a different audience or scope, so a downstream API receives a token meant for it. `TokenExchangeService`, `ITokenExchangeService`, in the `AppForeach.TokenExchange` library, registered with `AddTokenExchange`. Uses Keycloak's standard token exchange (V2), which the requesting client must enable (`standard.token.exchange.enabled`).

**Exchange client** — The Keycloak client that requests the exchange, set in `TokenExchangeOptions` (`TokenExchange:Authority`, `ClientId`, `ClientSecret`, optional `TokenEndpoint`; the samples copy them from `Keycloak:*`). `bff` in Poc.Yarp, `api` in Poc.Api.

**Pass-through** — Forwarding the incoming access token unchanged because token exchange is switched off (`TokenExchange:Enabled = false`, `TokenExchangeOptions`). The token must then already carry the downstream audience, requested at login through `TokenHandlerOptions.ConfigureOidcOptions` (often populated from `Keycloak:AdditionalScopes`).

**Subject token** — The incoming token being exchanged (the user's current access token).

**Resource** — The absolute http(s) URL of the downstream service the new token is for. The audience is looked up from it in `TokenExchange:Audiences` (audience → base URLs); unlisted URLs fall back to a hardcoded heuristic (`localhost:5149` → `api`, `localhost:7200` → `internalapi`, else `api`).

**Audience client scope** — The Keycloak scope that adds an audience to exchanged tokens. The default requested scope is `{audience}-audience`.

**`TokenExchangeDelegatingHandler`** — An `HttpClient` message handler that exchanges the incoming bearer token before each outgoing call. Used by `Poc.Api` to call `Poc.InternalApi`.

**`TokenExchangeTransform`** — The YARP request transform (`AppForeach.TokenExchange.Yarp`) that exchanges the access token for the proxy destination before forwarding. Added to every route with `AddReverseProxy().AddTokenExchangeTransform()`; used by `Poc.Yarp`.

## Infrastructure and samples

**YARP** — Microsoft's reverse proxy library; hosts the BFF in `Poc.Yarp`.

**Keycloak** — The open-source identity provider used throughout the samples.

**Redis** — The distributed cache backing `HybridCache` and the session index. Required; there is no in-memory fallback.

**Poc.Yarp / Poc.Api / Poc.InternalApi / Poc.BackgroundWorker** — The sample applications: the BFF, the first-hop API, the downstream API reached via token exchange, and a client-credentials worker.

**TokenHandler.BackgroundWorker** — The worker host in `src/` that runs the expiring-tokens refresh loop. Not the same as `Poc.BackgroundWorker`.

## Tooling

**AGENTS.md / CLAUDE.md** — Guidance for AI coding agents. `CLAUDE.md` only imports `AGENTS.md`.

**Context7** — A third-party MCP server (Upstash) that serves current library documentation to agents; declared in `.mcp.json`.

**MCP (Model Context Protocol)** — The protocol agents use to connect to tools such as Context7.
