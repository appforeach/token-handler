# AGENTS.md

## What this repo is

`AppForeach.TokenHandler` is a .NET 10 library implementing the **token handler (BFF) pattern** on top of Keycloak: the browser only ever holds an opaque `session-id` cookie, while access/refresh tokens live server-side in a cache and are injected as `Authorization: Bearer` on proxied requests. It also does RFC 8693 token exchange (service-to-service) and proactive refresh of expiring tokens.

- `src/AppForeach.TokenHandler` — the library
- `src/AppForeach.TokenHandler.BackgroundWorker` — worker host that refreshes tokens nearing expiry
- `samples/` — Poc.Yarp (BFF/YARP proxy), Poc.Api, Poc.InternalApi, Poc.BackgroundWorker (client-credentials, unrelated to the session cache), `poc-frontend` (React)
- `tests/` — xUnit + Moq for the library and the worker

Shared MSBuild properties (`TargetFramework`, `Nullable`, `ImplicitUsings`) live in the root `Directory.Build.props`; `tests/Directory.Build.props` adds the common test packages and `using Xunit`. Package versions are managed centrally in `Directory.Packages.props`, so `PackageReference` items in a `.csproj` must not carry a `Version`. The Dockerfiles build from the repo root so these files are in the build context.

There is no linter or formatter configured. CI (`.github/workflows/ci.yml`) restores, builds in Release and runs all tests on every branch push and on pull requests into `master`.

Domain terms (session ID, session index, subject token, audience, refresh window, etc.) are defined in [docs/GLOSSARY.md](docs/GLOSSARY.md); keep it updated when introducing or renaming a concept.

## Commands

```powershell
dotnet build AppForeach.TokenHandler.slnx
dotnet test AppForeach.TokenHandler.slnx

# single test class / method
dotnet test tests/AppForeach.TokenHandler.Tests --filter "FullyQualifiedName~TokenRefreshServiceTests"
dotnet test tests/AppForeach.TokenHandler.Tests --filter "FullyQualifiedName~TokenRefreshServiceTests.ShouldRefresh_..."

# coverage (only the coverlet.collector package is referenced, not coverlet.msbuild)
dotnet test --collect:"XPlat Code Coverage"
```

Running the stack:

```powershell
docker-compose up -d keycloak redis postgres   # infra only; or `docker-compose up -d --build` for everything
dotnet run --project samples/Poc.Api           # http://localhost:5149 (https 7126)
dotnet run --project samples/Poc.InternalApi   # https://localhost:7200 (http 5200)
dotnet run --project samples/Poc.Yarp          # http://localhost:5198 (https 7064)
dotnet run --project src/AppForeach.TokenHandler.BackgroundWorker
cd samples/poc-frontend; npm install; npm start   # port 3000 (the script is `start`, not `dev`)
```

Stop the stack with `docker-compose down` (add `-v` to also drop the Postgres/Redis volumes).

Local prerequisites: Redis on `localhost:6379` is **required** (see below), and the hosts file needs `127.0.0.1 keycloak` when running through docker-compose. Compose Keycloak runs `start-dev --import-realm --features=token-exchange` from `.keycloak/realms/poc-realm.json` (realm `poc`, test user `test` / `test123`, admin `admin` / `admin`). Keycloak is on 8080 and Redis on 6379; in compose the APIs listen on 8080 inside the container and are published as api→5149, internalapi→7200, yarp→5198, frontend→3000.

## Architecture

Three DI entry points in `Extensions/ConfigurationExtensions.cs`, each a different deployment role:

1. **`AddTokenHandler` + `UseTokenHandler`** — the BFF (used by Poc.Yarp). Registers cookie auth plus an OIDC scheme named `"oidc"` (code flow), `TokenHandlerController` (`/TokenHandler/authorize`, `/TokenHandler/logout`), and everything from #2. In `OnTokenValidated` it generates a new GUID session id, stores the token response via `ITokenStorageService`, and sets the `session-id` cookie (HttpOnly, Secure). `UseTokenHandler` adds `AuthenticationHeaderSubstitutionMiddleware`, which resolves the session from the cookie (or from an `Authorization: Bearer <value>` header, whose value is then treated as a session id), refreshes the token inline if `ITokenRefreshService.ShouldRefresh`, and overwrites `Authorization` with the real access token. If the session isn't found the request passes through untouched.
2. **`AddExpiringTokensRefreshInfrastructure`** — cache + storage + refresh services only (used by the BackgroundWorker host, and by #1). Registers Redis `IDistributedCache` (`InstanceName = "TokenHandler_"`), `HybridCache`, a `"TokenExchange"` named HttpClient, and the singletons `ITokenStorageService`, `ITokenRefreshService`, `IExpiringTokensRefreshService`. The worker loop (`ExpiringTokensRefreshWorker`) polls every `PollingIntervalInMinutes` (default 1 min) and calls `IExpiringTokensRefreshService.HandleAsync`.
3. **`AddTokenExchangeDelegatingHandler`** — API-side service-to-service exchange (used by Poc.Api): `TokenExchangeDelegatingHandler` is an `HttpClient` message handler that swaps the incoming bearer token for an exchanged one targeting the downstream resource.

### Token storage (non-obvious)

`TokenStorageService` writes the token to `HybridCache` under the raw session id **and** maintains a separate JSON set of all session ids in `IDistributedCache` under key `token-handler:sessions`. The index exists because `HybridCache` cannot enumerate keys; the background refresher iterates it. The index update is guarded only by an in-process `SemaphoreSlim` (there is a comment about needing a distributed lock to scale out), so concurrent writers on multiple instances can lose index entries. `HybridCacheExtensions.GetOrDefaultAsync` is a read-only lookup (both cache-write flags disabled). The refresher removes a session from the index when its token is gone from the cache.

There is **no in-memory fallback**: `AddStackExchangeRedisCache` is always registered with `RedisConnectionString` (default `localhost:6379`; hosts read it from `Redis:ConnectionString`), and `TokenStorageService` injects `IDistributedCache` directly. To run without Redis you must swap the registration (e.g. `AddDistributedMemoryCache`), which also loses cross-process sharing between the BFF and the worker.

### Refresh

`TokenRefreshService.ShouldRefresh` reads the JWT `exp` and refreshes when it is within `RefreshBeforeExpirationInMinutes` (default **5 min**; the worker overrides it from `ExpiringTokensRefreshWorker:RefreshBeforeExpirationInMinutes` via `ExpiringTokensRefreshWorkerOptions`; its appsettings.json sets 8 min). `RefreshAsync` posts `grant_type=refresh_token` to `{Authority}/protocol/openid-connect/token` with the client id/secret and keeps the old refresh/id token if Keycloak omits them. It returns `null` on any failure; callers just skip.

### Token exchange

`TokenExchangeService` (RFC 8693) reads client id/secret/authority from the **named `OpenIdConnectOptions` "oidc"** — hosts that don't call `AddTokenHandler` (Poc.Api) must configure that named option themselves. The target audience is derived from the resource URL by a hardcoded heuristic (`localhost:5149` → `api`, `localhost:7200` → `internalapi`, else `api`; marked TODO), and the default scope is `{audience}-audience`. Keycloak must have the `token-exchange` feature enabled and the matching audience client scopes configured; see `samples/Poc.Yarp/TOKEN-EXCHANGE-*.md`, `AUDIENCE-SECURITY-PATTERN.md` and `KEYCLOAK-AUDIENCE-CONFIG.md`. `docs/BACKGROUND-SERVICES-AUTHENTICATION.md` covers the client-credentials worker sample.

### Request flow in the samples

Browser → Poc.Yarp (cookie → middleware injects access token → `TokenExchangeTransform` exchanges it for the destination audience) → Poc.Api (JWT bearer validation, audience `api`) → optionally Poc.InternalApi via `TokenExchangeDelegatingHandler` (audience `internalapi`). The README has the full sequence diagram.

## Configuration gotchas

- Keycloak clients in the realm: `bff` (what Poc.Yarp uses as `Keycloak:ClientId`), `api`, `internalapi`, `account`. `TokenHandlerOptions.Default` (ClientId `poc-api`, secret `your-client-secret-here`) is only a placeholder fallback used by the worker — real secrets come from `Keycloak:*` configuration.
- `RequireHttpsMetadata = false` and the permissive dev CORS policy in Poc.Yarp are dev-only settings.
- Namespace oddity: the refresh service's namespace is `AppForeach.TokenHandler.Services.Expiring_Sessions_Refresh` (folder is `Expiring Tokens Refresh`); the class is `internal`.
