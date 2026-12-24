# AGENTS.md

## What this repo is

`AppForeach.TokenHandler` is a .NET 10 library implementing the **token handler (BFF) pattern** on top of Keycloak: the browser only ever holds an opaque `session-id` cookie, while access/refresh tokens live server-side in a cache and are injected as `Authorization: Bearer` on proxied requests. It also does proactive refresh of expiring tokens.

- `src/AppForeach.TokenHandler` — the token handler library (capability folders Authentication (including Endpoints), Sessions, Tokens, and Caching, with Options and Extensions subfolders as needed; namespaces follow folders; shared entry points and options live in Configuration).
- `samples/` — Poc.Yarp (BFF/YARP proxy), Poc.Api, Poc.InternalApi, Poc.BackgroundWorker (client credentials calling Poc.Api directly), `poc-frontend` (React)
- `tests/` — xUnit + Shouldly + Moq, one project for the library, including the refresh worker tests

Shared MSBuild properties (`TargetFramework`, `Nullable`, `ImplicitUsings`) live in the root `Directory.Build.props`; `tests/Directory.Build.props` adds the common test packages and global usings for `Xunit` and `Shouldly`. Package versions are managed centrally in `Directory.Packages.props`, so `PackageReference` items in a `.csproj` must not carry a `Version`. The Dockerfiles build from the repo root so these files are in the build context.

There is no linter or formatter configured. CI (`.github/workflows/ci.yml`) restores, builds in Release and runs all tests on every branch push and on pull requests into `master`.

Domain terms (session ID, session index, audience, refresh window, etc.) are defined in [docs/GLOSSARY.md](docs/GLOSSARY.md); keep it updated when introducing or renaming a concept.

## Test conventions

- Use Shouldly for all test assertions (for example, `actual.ShouldBe(expected)`, `result.ShouldNotBeNull()`, and `items.ShouldBeEmpty()`). Prefer specific assertion methods when available. Specify `Case.Sensitive` for case-sensitive string containment, prefix, and suffix checks, and use `ShouldBeOfType<T>()` on the exception returned by `Should.Throw<T>()` or `Should.ThrowAsync<T>()` when an exact exception type is required.
- Use the Context pattern when multiple tests repeat substantial setup (service providers, mocks, options, clocks, storage or HTTP handlers). Start with a focused context class that supplies sensible defaults, then customize only the dependencies or configuration relevant to each scenario.
- Create a fresh context for each test. The context owns and disposes resources it creates, including service providers, scopes and HTTP clients. Keep mutable state isolated between tests.
- Keep scenario-specific inputs, actions, assertions and mock verifications visible in the test. Expose relevant dependencies and configuration through the context so tests can express their own behavior directly.
- Keep a context private to its test class when it has a single consumer. Reuse an existing context or helper when appropriate, and use direct setup for simple tests that do not benefit from a context.
- See `SharedSessionContext` in `SharedSessionStorageTests` and `OidcEventsContext` in `TokenHandlerOpenIdConnectEventsTests` for examples.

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
cd samples/poc-frontend; npm install; npm start   # port 3000 (the script is `start`, not `dev`)
```

Stop the stack with `docker-compose down` (add `-v` to also drop the Postgres/Redis volumes).

Local prerequisites: Redis on `localhost:6379` is **required** (see below), and the hosts file needs `127.0.0.1 keycloak` when running through docker-compose. Compose Keycloak (`:latest`, 26.x) runs `start-dev --import-realm` from `.keycloak/realms/poc-realm.json` (realm `poc`, test user `test` / `test123`, admin `admin` / `admin`). The realm is imported only when it doesn't exist yet: Keycloak keeps it in the Postgres volume, so edits to the JSON need `docker-compose down -v` or the same change made through the admin console / `kcadm.sh`. Compose pins Keycloak's public URL (`KC_HOSTNAME=http://localhost:8080`, `KC_HOSTNAME_BACKCHANNEL_DYNAMIC=true`), so every token's `iss` is `http://localhost:8080/realms/poc` whether a client reached it as `localhost:8080` or `keycloak:8080`, while the token/JWKS endpoints still follow the request host; without it, an app run with `dotnet run` and an API in a container reject each other's tokens (`The issuer '…' is invalid`). Keycloak is on 8080 (its health endpoints on management port 9000) and Redis on 6379; in compose the APIs listen on 8080 inside the container and are published as api→5149, internalapi→7200, yarp→5198, frontend→3000.

## Architecture

Three DI entry points in AppForeach.TokenHandler (Configuration/), each for a different deployment role:

1. **`AddTokenHandler` + `UseTokenHandler`** — the BFF (used by Poc.Yarp). `AddTokenHandler` registers cookie auth plus an OIDC scheme named `"oidc"` (code flow), authorization services (`AddAuthorization`) and everything from #2. A host that calls `app.UseRouting()` itself (Poc.Yarp, the README) must call `app.UseAuthorization()` right after it: the `UseAuthorization` that `WebApplication` adds on its own would then run before routing, so userinfo's session policy throws "contains authorization metadata, but a middleware was not found" and a fallback policy blocks `/TokenHandler/login` (`TokenHandlerPipelineTests` pins both). It registers no MVC and no CORS services (they used to come from an `AddControllers()` call it no longer makes): a host with its own controllers calls `AddControllers()`, and one that uses `UseCors()` calls `AddCors()`. `app.UseTokenHandler()` (a `WebApplication` extension) adds the middleware and also maps the endpoints; there is no public mapping call (internal `Authentication/Extensions/EndpointMappingExtensions.cs`, minimal APIs, handlers resolved from `ILoginEndpoint`, `ILogoutEndpoint` and `IUserInfoEndpoint` scoped services): `GET /TokenHandler/login` and `POST /TokenHandler/logout` (POST only, so GET gets 405), both `AllowAnonymous`, and `GET /TokenHandler/userinfo` (profile JSON from session ID token claims), which explicitly requires the Cookies authentication scheme and disables cookie redirects. SessionTokenMiddleware resolves a usable access token before UserInfoEndpoint reads the latest stored ID token, using raw claim names and the configured OIDC role claim type. Host policies use login-time cookie ticket claims. Migrate from the removed TokenHandlerSessionDefaults scheme to CookieAuthenticationDefaults.AuthenticationScheme; resolve UserInfoEndpoint through DI or pass token storage, named OIDC options and a logger to its constructor. Other methods on those paths (not OPTIONS) get 405 with `Allow`, so they don't fall through to YARP's catch-all. Prefix and paths are set in `AddTokenHandler` through `TokenHandlerOptions.EndpointOptions` (`EndpointOptions`) and validated by `UseTokenHandler` (non-null prefix, non-empty and distinct paths, else `InvalidOperationException`); since `UseTokenHandler` resolves `TokenHandlerOptions`, missing Redis/OIDC settings also fail there, at startup. Endpoint names include the prefix unless it is the default (`TokenHandler.Login`, `TokenHandler[/bff].Login`). No route group is handed back, so hosts can't add their own policies or conventions to these endpoints. `Login` accepts local `returnUrl` paths by default and absolute HTTP(S) destinations matching a configured `AllowedRedirectUrls` prefix (scheme, host, effective port and case-sensitive path segment boundary). Missing, repeated, malformed or disallowed destinations fall back to `/`. Poc.Yarp binds `TokenHandler:AllowedRedirectUrls`; direct construction of `LoginEndpoint` requires `IOptions<TokenHandlerOptions>`. `AllowedOidcParameters` defaults to empty; hosts opt into names such as `acr_values` and `kc_idp_hint` (Poc.Yarp binds `TokenHandler:AllowedOidcParameters`). A single nonblank query value overrides host authorization defaults for that challenge through `AuthenticationProperties.Parameters` and the OIDC redirect event, including PAR. Missing, repeated or blank values retain defaults. Reserved names and case-insensitive duplicates fail options validation. `Logout` reads the session named by the configured cookie, revokes its refresh token through `ITokenService` (registered by `AddTokenHandler` only; posts to `{Authority}/protocol/openid-connect/revoke`, best effort with a 5-second limit, logged as a warning on failure), then removes the session and deletes that cookie and signs out of the `oidc` scheme, passing the stored ID token in `AuthenticationProperties.Parameters` (`LogoutEndpoint.IdTokenHintParameter`) for the library's `OnRedirectToIdentityProviderForSignOut` handler to send as `id_token_hint`. It keeps the OIDC handler's redirect to Keycloak's end-session endpoint, which returns to `TokenHandlerOptions.PostLogoutRedirectUri` (default `/`, validated as a local path or absolute http(s) URL, never taken from the request). Without a session it redirects there directly; if the sign-out throws (Keycloak unreachable), it logs a warning and redirects there with the local logout done. The OIDC scheme runs with `SaveTokens = false`: tokens live only in token storage, so `GetTokenAsync` returns `null`. Keycloak's `bff` client needs `<bff origin>/signout-callback-oidc` among its post logout redirect URIs (the realm JSON sets the frontend gateway sign-out callback as its allowed post-logout URI). In `OnTokenValidated` it stores the token response via `ITokenStorageService.StoreAsync` and attaches the returned session ID to the principal. Cookie authentication uses `SessionStore` to serialize and store the ticket under that same ID through `ITokenStorageService` and issues the opaque cookie. `UseTokenHandler` adds `SessionTokenMiddleware`, which resolves the session from the authenticated cookie ticket, calls `ITokenService.GetAccessToken`, and overwrites `Authorization` with it. The default token service retrieves the stored access token and enforces session expiration. Endpoints with `AllowAnonymous` (login, logout) pass through untouched; any other request without a session cookie, or whose session has no access token, gets 401.
2. **`AddExpiringTokensRefreshInfrastructure`** — cache + storage + refresh services only (used by a standalone host through #3, and by #1). Registers Redis `IDistributedCache` (`InstanceName = "TokenHandler_"`), the singleton replaceable `ICacheService` implementation, an `IDistributedLockProvider` using the same Redis connection/database, a `"TokenHandler"` named HttpClient for refresh (`TokenHandlerExtensions.TokenHandlerHttpClientName`), and the singletons `ITokenStorageService`, `ITokenService`, and `IBackgroundTokenRefreshService`.

3. **`AddExpiringTokensRefreshWorker(Action<TokenHandlerOptions>)`** — the opt-in hosted scheduler in the Configuration namespace. Both BFF and standalone hosts supply Redis, OIDC and refresh settings through the callback. The BFF and worker share infrastructure registered in either order. Pass the same Redis, OIDC credentials and token lifetime settings to both registrations in a BFF. A BFF can also enable the hosted service through `BackgroundRefreshOptions.Enabled` on `AddTokenHandler`. Both paths use `BackgroundTokenRefreshHostedService`, which calls `IBackgroundTokenRefreshService.HandleAsync` at the configured polling interval.

### Token storage (non-obvious)

`ICacheService` is the common typed and byte-oriented storage contract; its default `CacheService` uses `IDistributedCache` alone. `TokenStorageService` stores typed JSON token parameters under `token-handler:token:<session-id>` and maintains a JSON set of session IDs under `token-handler:sessions`. `TicketStorageService` stores protected ticket bytes under `token-handler:ticket:<session-id>`. The default `ISessionLockService` waits up to five seconds for required acquisitions during login, logout and session index writes. The refresh worker attempts each session lock once through `TryAcquireLockAsync` and skips busy sessions. BFF and worker instances hold the index lock for the full token/index add or remove operation. The refresher removes a session from the index when its token is gone from the cache.

There is **no in-memory fallback**: `AddStackExchangeRedisCache` is always registered with `RedisConnectionString` (hosts read it from `Redis:ConnectionString`), and token and ticket storage use the shared cache through `ICacheService`.

### Refresh

When absolute expiration is disabled, token storage assigns an explicit Redis cache expiration based on the access token's remaining JWT lifetime plus a five-minute refresh retry window. If JWT expiration is unavailable, the response's positive `expires_in` value is used, otherwise the response is retained for five minutes. Each successful refresh stores the new response with a new cache lifetime. `RefreshTokenOptions.AbsoluteExpirationInMinutes` (default zero) sets a fixed lifetime from login. The stored deadline survives rotation. Token records with a deadline are retained until cleanup so the latest refresh token can be revoked. Request-time token lookup and background sweeps check the deadline and revoke the refresh token on a best-effort basis before removing the token, ticket and session index entry. A positive duration also expires legacy records without a deadline on first encounter. `BackgroundTokenRefreshService` logs the session count for every sweep at Information level and reports stale-session cleanup. A Redis lock per session coordinates refresh, expiration and logout, separate from the session index lock.

Poc.Yarp binds `ExpiringTokensRefreshWorker` to `BackgroundRefreshOptions` and passes its values, Redis, OIDC credentials and token lifetime settings to `AddExpiringTokensRefreshWorker`. The same section sets the polling interval (default one minute), and `TokenHandler:AccessTokenOptions:RefreshBeforeExpirationInMinutes` sets the proactive refresh window.

The worker defaults to disabled. A standalone host supplies Redis, OIDC credentials and refresh settings via AddExpiringTokensRefreshWorker and enables BackgroundRefreshOptions.Enabled. Set ExpiringTokensRefreshWorker__Enabled=false on YARP when deploying a separate scheduler against the same session store to avoid redundant sweeps. Enable flags apply at startup. Configure both hosts with the same absolute expiration duration so both expire legacy sessions.

`TokenService.ShouldRefresh` reads the JWT `exp` and refreshes when it is within `RefreshBeforeExpirationInMinutes` (default **5 min**; standalone hosts supply it through `AccessTokenOptions`). `RefreshAsync` posts `grant_type=refresh_token` to `{Authority}/protocol/openid-connect/token` with the client id/secret and keeps the old refresh/id token if Keycloak omits them. It returns `null` when no refresh token is available, the endpoint responds unsuccessfully, or the response lacks an access token; HTTP exceptions propagate. Callers handle failure according to their request or worker flow.

### Downstream access

Poc.Yarp requests both API audience scopes at login through Keycloak:AdditionalScopes. Poc.Api forwards the incoming bearer token to Poc.InternalApi. Both APIs validate their own audience. The old RFC 8693 implementation and setup are archived at Git tag archive/token-exchange-v1.

### Request flow in the samples

Poc.Yarp sets `MapInboundClaims = false`, `NameClaimType = "preferred_username"` and `RoleClaimType = "roles"` via `ConfigureOidcOptions`. The realm JSON gives the `bff` client a dedicated `realm-roles-mapper` (User Realm Role, multivalued String, claim `roles`, ID token inclusion enabled). Existing local realms can receive the mapper through the Keycloak admin console under Clients > bff > Client scopes > bff-dedicated > Mappers, followed by a fresh login. The library retains its name and role defaults and framework inbound mapping behavior, with host overrides through the OIDC callback. Userinfo reads raw roles from the latest stored ID token while cookie authorization uses the login-time principal.

Browser → Poc.Yarp (cookie → middleware injects access token) → Poc.Api (JWT bearer validation, audience api) → optionally Poc.InternalApi (forwarded bearer token, audience internalapi). The README has the sequence diagram.

## Configuration gotchas

- Keycloak clients in the realm: `bff` (what Poc.Yarp uses as `Keycloak:ClientId`), `api`, `internalapi`, `account`. Configure real client credentials through `Keycloak:*` configuration.
- `RequireHttpsMetadata = false` and the permissive dev CORS policy in Poc.Yarp are dev-only settings.
