# AGENTS.md

## What this repo is

`AppForeach.TokenHandler` is a .NET 10 library implementing the **token handler (BFF) pattern** on top of Keycloak: the browser only ever holds an opaque `session-id` cookie, while access/refresh tokens live server-side in a cache and are injected as `Authorization: Bearer` on proxied requests. It also does proactive refresh of expiring tokens. RFC 8693 token exchange (service-to-service) is a separate library, `AppForeach.TokenExchange`; neither project references the other, so keep them decoupled.

- `src/AppForeach.TokenHandler` — the token handler library
- `src/AppForeach.TokenExchange` — the token exchange library
- `src/AppForeach.TokenExchange.Yarp` — `TokenExchangeTransform`, exchange for YARP-proxied requests (depends on `AppForeach.TokenExchange` and `Yarp.ReverseProxy`)
- `src/AppForeach.TokenHandler.BackgroundWorker` — worker host that refreshes tokens nearing expiry
- `samples/` — Poc.Yarp (BFF/YARP proxy), Poc.Api, Poc.InternalApi, Poc.BackgroundWorker (client-credentials, unrelated to the session cache), `poc-frontend` (React)
- `tests/` — xUnit + Moq, one project per library plus the worker

Shared MSBuild properties (`TargetFramework`, `Nullable`, `ImplicitUsings`) live in the root `Directory.Build.props`; `tests/Directory.Build.props` adds the common test packages and `using Xunit`. Package versions are managed centrally in `Directory.Packages.props`, so `PackageReference` items in a `.csproj` must not carry a `Version`. The Dockerfiles build from the repo root so these files are in the build context.

There is no linter or formatter configured. CI (`.github/workflows/ci.yml`) restores, builds in Release and runs all tests on every branch push and on pull requests into `master`.

Domain terms (session ID, session index, subject token, audience, refresh window, etc.) are defined in [docs/GLOSSARY.md](docs/GLOSSARY.md); keep it updated when introducing or renaming a concept.

## Commands

```powershell
dotnet build AppForeach.TokenHandler.slnx
dotnet test AppForeach.TokenHandler.slnx

# single test class / method
dotnet test tests/AppForeach.TokenHandler.Tests --filter "FullyQualifiedName~TokenServiceTests"
dotnet test tests/AppForeach.TokenHandler.Tests --filter "FullyQualifiedName~TokenServiceTests.ShouldRefresh_..."

# coverage (only the coverlet.collector package is referenced, not coverlet.msbuild)
dotnet test --collect:"XPlat Code Coverage"
```

Running the stack:

```powershell
docker-compose up -d keycloak redis postgres   # infra only; or `docker-compose up -d --build` for everything
dotnet run --project samples/Poc.Api           # http://localhost:5149 (https 7126)
dotnet run --project samples/Poc.InternalApi   # https://localhost:7200 (http 5200)
dotnet run --project samples/Poc.Yarp          # http://localhost:5198 (https 7064)
# Optional standalone refresh worker (disabled by default; disable YARP hosted refresh first)
$env:ExpiringTokensRefreshWorker__Enabled = 'true'
dotnet run --project src/AppForeach.TokenHandler.BackgroundWorker
cd samples/poc-frontend; npm install; npm start   # port 3000 (the script is `start`, not `dev`)
```

Stop the stack with `docker-compose down` (add `-v` to also drop the Postgres/Redis volumes).

Local prerequisites: Redis on `localhost:6379` is **required** (see below), and the hosts file needs `127.0.0.1 keycloak` when running through docker-compose. Compose Keycloak (`:latest`, 26.x) runs `start-dev --import-realm` from `.keycloak/realms/poc-realm.json` (realm `poc`, test user `test` / `test123`, admin `admin` / `admin`). The realm is imported only when it doesn't exist yet: Keycloak keeps it in the Postgres volume, so edits to the JSON need `docker-compose down -v` or the same change made through the admin console / `kcadm.sh`. Compose pins Keycloak's public URL (`KC_HOSTNAME=http://localhost:8080`, `KC_HOSTNAME_BACKCHANNEL_DYNAMIC=true`), so every token's `iss` is `http://localhost:8080/realms/poc` whether a client reached it as `localhost:8080` or `keycloak:8080`, while the token/JWKS endpoints still follow the request host; without it, an app run with `dotnet run` and an API in a container reject each other's tokens (`The issuer '…' is invalid`). Keycloak is on 8080 (its health endpoints on management port 9000) and Redis on 6379; in compose the APIs listen on 8080 inside the container and are published as api→5149, internalapi→7200, yarp→5198, frontend→3000.

## Architecture

Three DI entry points, each a different deployment role. #1 and #2 are in `AppForeach.TokenHandler` (`Extensions/ConfigurationExtensions.cs`), #3 in `AppForeach.TokenExchange` (`Extensions/TokenExchangeConfigurationExtensions.cs`):

1. **`AddTokenHandler` + `UseTokenHandler`** — the BFF (used by Poc.Yarp). `AddTokenHandler` registers cookie auth plus an OIDC scheme named `"oidc"` (code flow), authorization services (`AddAuthorization`) and everything from #2. A host that calls `app.UseRouting()` itself (Poc.Yarp, the README) must call `app.UseAuthorization()` right after it: the `UseAuthorization` that `WebApplication` adds on its own would then run before routing, so userinfo's session policy throws "contains authorization metadata, but a middleware was not found" and a fallback policy blocks `/TokenHandler/login` (`TokenHandlerPipelineTests` pins both). It registers no MVC and no CORS services (they used to come from an `AddControllers()` call it no longer makes): a host with its own controllers calls `AddControllers()`, and one that uses `UseCors()` calls `AddCors()`. `app.UseTokenHandler()` (a `WebApplication` extension) adds the middleware and also maps the endpoints; there is no public mapping call (internal `Endpoints/Extensions.cs`, minimal APIs, handlers resolved from `ILoginService`, `ILogoutService` and `IUserInfoService` scoped services): `GET /TokenHandler/login` and `POST /TokenHandler/logout` (POST only, so GET gets 405), both `AllowAnonymous`, and `GET /TokenHandler/userinfo` (profile JSON from session ID token claims), which explicitly requires the Cookies authentication scheme and disables cookie redirects. SessionTokenMiddleware resolves a usable access token before UserInfoService reads the latest stored ID token, including after request-time refresh, using raw claim names and the configured OIDC role claim type. Host policies use login-time cookie ticket claims. Migrate from the removed TokenHandlerSessionDefaults scheme to CookieAuthenticationDefaults.AuthenticationScheme; resolve UserInfoService through DI or pass token storage, named OIDC options and a logger to its constructor. Other methods on those paths (not OPTIONS) get 405 with `Allow`, so they don't fall through to YARP's catch-all. Prefix and paths are set in `AddTokenHandler` through `TokenHandlerOptions.EndpointOptions` (`TokenHandlerEndpointOptions`) and validated by `UseTokenHandler` (non-null prefix, non-empty and distinct paths, else `InvalidOperationException`); since `UseTokenHandler` resolves `TokenHandlerOptions`, missing Redis/OIDC settings also fail there, at startup. Endpoint names include the prefix unless it is the default (`TokenHandler.Login`, `TokenHandler[/bff].Login`). No route group is handed back, so hosts can't add their own policies or conventions to these endpoints. `Login` accepts only a local `returnUrl` (`/...`). `Logout` reads the session named by the configured cookie, revokes its refresh token through `ITokenService` (registered by `AddTokenHandler` only; posts to `{Authority}/protocol/openid-connect/revoke`, best effort with a 5-second limit, logged as a warning on failure), then removes the session and deletes that cookie and signs out of the `oidc` scheme, passing the stored ID token in `AuthenticationProperties.Parameters` (`LogoutService.IdTokenHintParameter`) for the library's `OnRedirectToIdentityProviderForSignOut` handler to send as `id_token_hint`. It keeps the OIDC handler's redirect to Keycloak's end-session endpoint, which returns to `TokenHandlerOptions.PostLogoutRedirectUri` (default `/`, validated as a local path or absolute http(s) URL, never taken from the request). Without a session it redirects there directly; if the sign-out throws (Keycloak unreachable), it logs a warning and redirects there with the local logout done. The OIDC scheme runs with `SaveTokens = false`: tokens live only in token storage, so `GetTokenAsync` returns `null`. Keycloak's `bff` client needs `<bff origin>/signout-callback-oidc` among its post logout redirect URIs (the realm JSON sets `post.logout.redirect.uris` to `+`). It does not register token exchange: a BFF that exchanges (Poc.Yarp) also calls #3. In `OnTokenValidated` it stores the token response via `ITokenStorageService.StoreAsync` and attaches the returned session ID to the principal. Cookie authentication uses `SessionStore` to serialize and store the ticket under that same ID through `ITokenStorageService` and issues the opaque cookie. `UseTokenHandler` adds `SessionTokenMiddleware`, which resolves the session from the authenticated cookie ticket, calls `ITokenService.GetAccessToken`, and overwrites `Authorization` with it. The default token service refreshes the token inline when `ITokenService.ShouldRefresh` applies. Endpoints with `AllowAnonymous` (login, logout) pass through untouched; any other request without a session cookie, or whose session has no access token, gets 401.
2. **`AddExpiringTokensRefreshInfrastructure`** — cache + storage + refresh services only (used by the BackgroundWorker host, and by #1). Registers Redis `IDistributedCache` (`InstanceName = "TokenHandler_"`), the singleton replaceable `ICacheService` implementation, an `IDistributedLockProvider` using the same Redis connection/database, a `"TokenHandler"` named HttpClient for refresh (`ConfigurationExtensions.TokenHandlerHttpClientName`), and the singletons `ITokenStorageService`, `ITokenService`, and `IBackgroundTokenRefreshService`. The worker loop (`ExpiringTokensRefreshWorker`) polls every `PollingIntervalInMinutes` (default 1 min) and calls `IBackgroundTokenRefreshService.HandleAsync`.
3. **`AddTokenExchange(configure?)`** — token exchange. Registers `TokenExchangeOptions`, a `"TokenExchange"` named HttpClient, `ITokenExchangeService` (scoped) and `TokenExchangeDelegatingHandler` (transient). Used by Poc.Api, which references only this library: `TokenExchangeDelegatingHandler` is an `HttpClient` message handler that swaps the incoming bearer token for an exchanged one targeting the downstream resource. Poc.Yarp also calls `AddTokenExchangeTransform()` on its `AddReverseProxy()` builder (`AppForeach.TokenExchange.Yarp`, `Extensions/ReverseProxyBuilderExtensions.cs`), which adds the scoped `TokenExchangeTransform` to every route; it resolves the transform per request and exchanges for the route's `DestinationPrefix`.

### Token storage (non-obvious)

`ICacheService` is the common typed, byte-oriented and distributed-lock contract; its default `CacheService` uses `IDistributedCache` alone. `TokenStorageService` stores typed JSON token parameters under `token-handler:token:<session-id>` and maintains a JSON set of session IDs under `token-handler:sessions`. `TicketStorageService` stores protected ticket bytes under `token-handler:ticket:<session-id>`. BFF and worker instances use a Redis-backed lock on the index key for the full token/index add or remove operation, with a five-second acquisition timeout. The refresher removes a session from the index when its token is gone from the cache.

There is **no in-memory fallback**: `AddStackExchangeRedisCache` is always registered with `RedisConnectionString` (hosts read it from `Redis:ConnectionString`), and token and ticket storage use the shared cache through `ICacheService`.

### Refresh

Token storage assigns an explicit Redis cache expiration based on the access token's remaining JWT lifetime plus a five-minute refresh retry window. If JWT expiration is unavailable, the response's positive `expires_in` value is used, otherwise the response is retained for five minutes. Each successful refresh stores the new response with a new lifetime. `BackgroundTokenRefreshService` logs the session count for every sweep at Information level and reports stale-session cleanup. The Redis lock coordinates session index mutations; per-session refresh and logout coordination remain outstanding, so use one proactive scheduler per Redis session store.

Poc.Yarp enables proactive refresh by default through `TokenHandler:BackgroundRefreshOptions:Enabled`. The same options group sets its polling interval (default one minute), and `TokenHandler:AccessTokenOptions:RefreshBeforeExpirationInMinutes` sets the refresh window shared with request-time refresh. Other BFF hosts opt in through `AddTokenHandler` by setting `BackgroundRefreshOptions.Enabled`. Both the standalone worker and BFF hosted service derive from `PeriodicTokenRefreshService` and call `IBackgroundTokenRefreshService.HandleAsync`.

The standalone worker defaults to disabled and exits without initializing Redis or OIDC when launched. Existing standalone deployments must explicitly set `ExpiringTokensRefreshWorker:Enabled=true` to run. Use `TokenHandler__BackgroundRefreshOptions__Enabled=false` on YARP when deploying the standalone scheduler against the same session store. Enable flags apply at startup. Run one proactive scheduler per Redis session store until distributed refresh coordination is available.

`TokenService.ShouldRefresh` reads the JWT `exp` and refreshes when it is within `RefreshBeforeExpirationInMinutes` (default **5 min**; the worker overrides it from `ExpiringTokensRefreshWorker:RefreshBeforeExpirationInMinutes` via `ExpiringTokensRefreshWorkerOptions`; its appsettings.json sets 8 min). `RefreshAsync` posts `grant_type=refresh_token` to `{Authority}/protocol/openid-connect/token` with the client id/secret and keeps the old refresh/id token if Keycloak omits them. It returns `null` when no refresh token is available, the endpoint responds unsuccessfully, or the response lacks an access token; HTTP exceptions propagate. Callers handle failure according to their request or worker flow.

### Token exchange

`TokenExchangeService` (RFC 8693) takes the requesting client's id/secret and the authority from `TokenExchangeOptions` (`Authority`, `ClientId`, `ClientSecret`); the samples fill them from `Keycloak:*` in the `AddTokenExchange` callback, after binding the `TokenExchange` section. The token endpoint is `TokenExchangeOptions.TokenEndpoint` if set, else `{Authority}/protocol/openid-connect/token` (no OIDC discovery). The target audience comes from `TokenExchange:Audiences` (`TokenExchangeOptions.Audiences`), which is keyed by audience and lists the base URLs that audience covers, because configuration keys can't contain `:`. A resource URL under one of those base URLs gets that audience; scheme, host and port must match. Unlisted URLs fall back to a hardcoded heuristic (`localhost:5149` → `api`, `localhost:7200` → `internalapi`, else `api`). The default scope is `{audience}-audience`. In docker-compose the hosts reach each other by service name, so compose overrides the mapping (`TokenExchange__Audiences__internalapi__0=http://internalapi:8080`, `…api__0=http://api:8080`) together with `InternalApi__BaseUrl`. Keycloak serves it with **standard token exchange (V2)**: the requesting client (`bff`, and `api` for the InternalApi hop) needs the client attribute `standard.token.exchange.enabled: "true"` (admin console: *Capability config → Standard token exchange*), and the `{audience}-audience` scope must be one of that client's optional scopes. Do not enable the legacy `--features=token-exchange` (V1): without the V1 fine-grained permissions, a client lacking the V2 switch gets the misleading `403 "Client not allowed to exchange"`. V2 ignores the `resource` parameter the service sends. The `samples/Poc.Yarp/TOKEN-EXCHANGE-*.md`, `AUDIENCE-SECURITY-PATTERN.md` and `KEYCLOAK-AUDIENCE-CONFIG.md` notes predate V2 and describe the V1 permission setup.

Exchange can be switched off with `TokenExchange:Enabled = false` (`TokenExchangeOptions`, default `true`), read by `TokenExchangeDelegatingHandler` and `TokenExchangeTransform`; the incoming token is then forwarded unchanged (pass-through). Downstream APIs still validate their audience, so the BFF must request those audiences at login via `Keycloak:AdditionalScopes` (`TokenHandlerOptions.AdditionalScopes`), e.g. `["api-audience", "internalapi-audience"]`; otherwise Poc.Api answers `401 invalid_token "The audience '(null)' is invalid"`. That same 401 is what you see when exchange is on but Keycloak rejects it: `TokenExchangeTransform` logs the failure and forwards the original token.

### Request flow in the samples

Browser → Poc.Yarp (cookie → middleware injects access token → `TokenExchangeTransform` exchanges it for the destination audience) → Poc.Api (JWT bearer validation, audience `api`) → optionally Poc.InternalApi via `TokenExchangeDelegatingHandler` (audience `internalapi`). The README has the full sequence diagram.

## Configuration gotchas

- Keycloak clients in the realm: `bff` (what Poc.Yarp uses as `Keycloak:ClientId`), `api`, `internalapi`, `account`. `TokenHandlerOptions.Default` (ClientId `poc-api`, secret `your-client-secret-here`) is only a placeholder fallback used by the worker — real secrets come from `Keycloak:*` configuration.
- `RequireHttpsMetadata = false` and the permissive dev CORS policy in Poc.Yarp are dev-only settings.
