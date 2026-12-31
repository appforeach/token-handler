# Sample Application

This is a proof of concept application that demonstrates the integration of:
- ASP.NET Core Web API with Keycloak authentication
- Keycloak for identity and access management
- YARP reverse proxy
- React minimalistic frontend
- Docker Compose setup

New to the token handler? Start with [docs/TOKEN-HANDLER-ONBOARDING.md](docs/TOKEN-HANDLER-ONBOARDING.md).

For browser acceptance tests against the real services, see the [E2E test README](tests/AppForeach.TokenHandler.Tests.e2e/README.md).

Use the [Token Handler security audit plan](docs/security/AUDIT-PLAN.md) to review a release. Copy the [security audit worksheet](docs/security/AUDIT-TEMPLATE.md) for other projects.

To run an assisted review, give your agent the [security-audit skill](.agents/skills/security-audit/SKILL.md) and this request.

> Follow `.agents/skills/security-audit/SKILL.md` to audit the current revision using the project plan. Return the dated report here and identify any checks that need deployment evidence.

To reuse the skill elsewhere, copy the `security-audit` directory into the other project's skills directory. The skill includes fallback checks and a report format for projects without audit documents.

## Usage in YAPP projects

In Program.CS of your YAPP project, you can add the token handler as follows:

```csharp
  using AppForeach.TokenHandler.Configuration;

  builder.Services.AddTokenHandler(options =>
        {
            var keycloak = builder.Configuration.GetSection("Keycloak");
            options.ConfigureOidcOptions = oidcOptions =>
            {
                oidcOptions.Authority = keycloak["Authority"];
                oidcOptions.ClientId = keycloak["ClientId"];
                oidcOptions.ClientSecret = keycloak["ClientSecret"];
                foreach (var scope in keycloak.GetSection("AdditionalScopes").Get<List<string>>() ?? [])
                {
                    oidcOptions.Scope.Add(scope);
                }
            };
            options.CookieOptions.ExpireTimeSpan = TimeSpan.FromDays(30);
            options.CookieOptions.SlidingExpiration = true;
            options.CacheOptions.RedisConnectionString = builder.Configuration["Redis:ConnectionString"] ?? string.Empty;
            // Optional: options.EndpointOptions.RoutePrefix / LoginPath / LogoutPath / UserInfoPath
            // Optional: options.PostLogoutRedirectUri = "https://localhost:3000/";  // after logout; default "/"
            // Optional: options.LoginFailureRedirectUri = "https://frontend.example/login-error";
        });

  var app = builder.Build();

  app.UseRouting();
  app.UseAuthorization();           // after UseRouting, so endpoint authorization metadata is enforced
  app.UseTokenHandler();            // swaps the session cookie for the access token and maps
                                    // /TokenHandler/login, /TokenHandler/logout, /TokenHandler/userinfo
```

`UseTokenHandler` maps the login, logout and user info endpoints using minimal APIs. Configure their prefix and paths through `TokenHandlerOptions.EndpointOptions` in `AddTokenHandler`. Login and logout allow anonymous users. `/userinfo` requires a token handler session from the configured session cookie (default `session-id`) and answers 401 without one. Userinfo explicitly requires the ASP.NET Core Cookies scheme and a usable access token from SessionTokenMiddleware. Cookie redirects are disabled on this endpoint. The authenticated principal carries the login-time ticket claims.

Login accepts a single well-formed local return path in `returnUrl` by default. To allow an external destination, configure `options.AllowedRedirectUrls = ["https://frontend.example/app"]` in `AddTokenHandler`. Absolute HTTP(S) prefixes must match the scheme, host, effective port and case-sensitive path at a segment boundary. An origin prefix allows all paths on that origin. Query strings and fragments are preserved on the destination; configured prefixes cannot contain either. Missing, duplicated, malformed or disallowed destinations fall back to `/`. Poc.Yarp binds `TokenHandler:AllowedRedirectUrls` from configuration and demonstrates opting into the local frontend origin. Direct construction of `LoginEndpoint` now requires `IOptions<TokenHandlerOptions>`.

Hosts can opt into per-login OIDC authorization parameters with `options.AllowedOidcParameters = ["acr_values", "kc_idp_hint"]`. For example, `/TokenHandler/login?returnUrl=/home&acr_values=partner%20mfa&kc_idp_hint=partner` forwards the decoded hints to Keycloak. The list defaults to empty. A single nonblank query value overrides the host's default for that challenge only, including when using pushed authorization requests. Missing, blank or repeated values retain host defaults. Names are matched case-insensitively and forwarded using the configured name. Reserved protocol names such as `state`, `redirect_uri`, `client_id`, `scope` and `returnUrl` cannot be configured. Keycloak determines how to honor the hints and authenticate the user. Poc.Yarp binds `TokenHandler:AllowedOidcParameters` and demonstrates these two approved names.

Logout accepts only POST (submit a form from the frontend; a link, GET or `fetch` won't do). It revokes the session's refresh token at Keycloak (best effort: a failure is logged and logout continues), removes the session and its cookie, and redirects to Keycloak's end-session endpoint with the session's stored ID token as `id_token_hint`, so the Keycloak session ends too. The client therefore needs the configured signed-out callback among its *Valid post logout redirect URIs* (`/signout-callback-oidc` by default; Poc.Yarp uses `/gateway/signout-callback-oidc`). Where the browser ends up afterwards is `options.PostLogoutRedirectUri` (a local path or an absolute http(s) URL such as the SPA's origin, default `/`); it never comes from the request. The access token is not revoked: APIs validate it locally and accept it until it expires. Tokens are never stored in the browser: the OIDC scheme runs with `SaveTokens = false`, so `HttpContext.GetTokenAsync(...)` returns `null`; read them from `ITokenStorageService` by session ID.

### Expired login attempts

If the temporary OIDC correlation cookie expires or is missing when the identity provider returns the browser to the BFF, the login callback is rejected. By default, the token handler responds with HTTP 400 and a message explaining how to sign in again. Set `options.LoginFailureRedirectUri` to redirect the browser to your application's recovery page instead. The option accepts a local path or an absolute HTTP(S) URL. Make the destination accessible to anonymous users and provide a Login action that starts a fresh request to the configured login endpoint. The recovery handler applies specifically to OIDC correlation failures. Other authentication failures continue through the host's normal error handling.

### Namespace migration

The library is organized by capability. Existing consumers must update their C# imports when upgrading to this layout.

| Types | Namespace |
|---|---|
| `AddTokenHandler`, `UseTokenHandler`, `AddExpiringTokensRefreshWorker`, `AddExpiringTokensRefreshInfrastructure` | `AppForeach.TokenHandler.Configuration` |
| `TokenHandlerOptions` | `AppForeach.TokenHandler.Configuration` |
| Login and logout services and interfaces | `AppForeach.TokenHandler.Authentication.Endpoints` |
| `CookieOptions`, `EndpointOptions` | `AppForeach.TokenHandler.Authentication.Options` |
| `IUserInfoEndpoint`, `UserInfoEndpoint`, `UserInfoResponse` | `AppForeach.TokenHandler.Authentication.Endpoints` |
| Session, ticket and token storage services and middleware | `AppForeach.TokenHandler.Sessions` |
| `HttpContextExtensions` | `AppForeach.TokenHandler.Sessions.Extensions` |
| `IKeycloakClient` | `AppForeach.TokenHandler.Keycloak` |
| `ITokenService`, `TokenService`, `OAuthTokenResponse`, time provider | `AppForeach.TokenHandler.Tokens` |
| `AccessTokenOptions`, `RefreshTokenOptions` | `AppForeach.TokenHandler.Tokens.Options` |
| Background refresh services | `AppForeach.TokenHandler.Tokens.Refresh` |
| `BackgroundRefreshOptions` | `AppForeach.TokenHandler.Tokens.Refresh.Options` |
| `ICacheService`, `CacheService` | `AppForeach.TokenHandler.Caching` |
| `CacheOptions` | `AppForeach.TokenHandler.Caching.Options` |
| `TokenHandlerDefaults` | `AppForeach.TokenHandler.Authentication` |

### User info and endpoint customization

`GET /TokenHandler/userinfo` returns JSON with the fields `sub`, `preferred_username`, `name`, `given_name`, `family_name`, `email`, `email_verified` and `roles`. Missing profile fields are null and missing roles produce an empty array. Roles use the configured OIDC role claim type. The response is derived from the latest stored ID token and includes `Cache-Control: no-store`.

`AddTokenHandler` registers `ILoginEndpoint`, `ILogoutEndpoint` and `IUserInfoEndpoint` with scoped lifetimes. To customize an endpoint, register an implementation of its interface from `AppForeach.TokenHandler.Authentication.Endpoints` in your host's service collection. For example, register `builder.Services.AddScoped<IUserInfoEndpoint, CustomUserInfoEndpoint>()` before `AddTokenHandler`. Each service receives the request context and returns a `Task<IResult>`. The default `UserInfoEndpoint` now requires `ITokenStorageService`, `IOptionsMonitor<OpenIdConnectOptions>`, and `ILogger<UserInfoEndpoint>`; resolve it through DI or supply these dependencies. Hosts migrating from the removed `TokenHandlerSessionDefaults` scheme should use `CookieAuthenticationDefaults.AuthenticationScheme` in authorization policies. These policies use ticket claims recorded at login. The original `token_handler_session_id` claim remains in the ticket; userinfo reads the latest stored profile independently.

`AddTokenHandler` uses `Cookies` as the default authentication scheme and `oidc` as the default challenge scheme, so unqualified challenges redirect to Keycloak. `/TokenHandler/login` explicitly challenges `oidc` and starts Keycloak login. The browser has one opaque authentication cookie (default name `session-id`) whose server-side ticket and token session use the same session ID. Cookie attributes are configured through `TokenHandlerOptions.CookieOptions`: `HttpOnly` defaults to true, `Secure` to true, `SameSite` to Lax, and sliding expiration to true. The ticket lifetime defaults to 14 days; `MaxAge` defaults to that same `ExpireTimeSpan`, so the browser cookie persists for the ticket lifetime. Hosts can override these values in `AddTokenHandler`. The cookie middleware renews the ticket under the same session ID when sliding expiration applies.

Call `app.UseAuthorization()` right after `app.UseRouting()` when your host calls `UseRouting()` itself. `WebApplication` adds `UseAuthorization` on its own, but in that case it runs before routing and can't see any endpoint: `/userinfo`'s own session policy then fails every request with "contains authorization metadata, but a middleware was not found", and a fallback policy blocks `/TokenHandler/login` despite its `AllowAnonymous`.

`AddTokenHandler` registers authentication and authorization, but no longer MVC or CORS services (it used to call `AddControllers()`). If your host has its own controllers, call `builder.Services.AddControllers()`; if it uses `app.UseCors()`, call `builder.Services.AddCors(...)`.

Authority and client credentials are required. Configure OIDC settings through `TokenHandlerOptions.ConfigureOidcOptions`; the action is applied to named `"oidc"` options after library defaults, so host scalar values take precedence. The token handler installs its own `OpenIdConnectEvents` implementation after this callback; event callbacks assigned by the host are replaced. Missing OIDC values are reported when the named options are resolved. Redis is required too: set `Redis:ConnectionString` explicitly in configuration; resolving `TokenHandlerOptions` fails if it is absent or whitespace. The refresh window and Redis connection remain on `TokenHandlerOptions`. The cookie name (default `session-id`), attributes, and lifetime are configured together through `TokenHandlerOptions.CookieOptions`.

OIDC defaults to `preferred_username` for the principal name and `roles` for role checks, with ASP.NET Core's default inbound claim mapping enabled. For providers issuing raw claim names, configure the following inside the existing `ConfigureOidcOptions` callback alongside the authority and credentials:

```csharp
oidcOptions.MapInboundClaims = false;
oidcOptions.TokenValidationParameters.NameClaimType = "preferred_username";
oidcOptions.TokenValidationParameters.RoleClaimType = "roles";
```

This preserves raw claim types, including `roles`, which inbound mapping normally translates to `ClaimTypes.Role`. Choose claim types matching the provider's ID token. Cookie authorization uses the principal established at login. Userinfo reads the latest stored ID token using raw claim names and the configured role claim type, allowing refreshed profile roles to appear independently of the cookie ticket.

Poc.Yarp uses these settings with the sample Keycloak realm. Its `bff` client has a `realm-roles-mapper` that emits permitted realm roles as a multivalued string `roles` claim in the ID token. For an existing local realm, open the Keycloak admin console, select the `poc` realm, then Clients > bff > Client scopes > bff-dedicated > Mappers. Add a User Realm Role mapper named `realm-roles-mapper`, set the token claim name to `roles`, claim JSON type to String, enable Multivalued and Add to ID token, and disable inclusion in the access token, userinfo and introspection. Sign in again to obtain an updated ID token and cookie ticket.

The Data Protection key ring is stored in Redis using `CacheOptions.RedisConnectionString` and `CacheOptions.DataProtectionKeysRedisKey` (default `TokenHandler:DataProtectionKeys`). BFF instances sharing cookies must use the same Redis key and Data Protection application name. Redis persistence should be enabled so a restart does not discard the key ring; Redis storage does not encrypt key material at rest.

### Server-side ticket protection

The BFF encrypts and verifies server-side authentication tickets through the same Redis-backed Data Protection key ring as the browser cookie. Each stored ticket is bound to its session ID. BFF replicas that serve the same sessions need the same ticket cache and key ring.

Users with an existing unprotected ticket must sign in again after upgrading.

Code that constructs `SessionStore` directly must pass an `ITicketStorageService`, an `ISessionService`, the application's `IDataProtectionProvider`, and an `ISessionLockService`. `AddTokenHandler` supplies them through dependency injection.

### Downstream API access

The BFF forwards the session's access token to Poc.Api, which forwards the bearer token to Poc.InternalApi. Both APIs validate their own audience. Configure the BFF's Keycloak client with the optional scopes api-audience and internalapi-audience and request both through Keycloak:AdditionalScopes.

The previous RFC 8693 token exchange libraries, tests and sample integration are available at Git tag `archive/token-exchange-v1`.

## Prerequisites

- Docker and Docker Compose
- .NET 10.0 SDK
- Node.js 16

## Setup Instructions (TODO: clean up this section)

1. Start the application:
```bash
docker-compose build
docker-compose up -d
```

2. Access Keycloak at http://localhost:8080
   - Realm "poc" is already created with a client and a user for testing purposes. See the file `.keycloak/realms/poc-realm.json`.
   - If you want to set it up manually, follow these steps:
   	- Create a new realm named "poc"
   	- Create a new client within this realm:
    	 - Client ID: poc-api
    	 - Client Protocol: openid-connect
    	 - Valid Redirect URIs: http://localhost:3000/*
    	 - Web Origins: http://localhost:3000
   	- Create a new user:
    	 - Username: test
    	 - Email: test@example.com
    	 - Password: test123
    	 - Password not temporary
    	 - Email Verified: true
    	- Get the client secret - needed for the API configuration
      - poc-api client
      - Credentials tab
      - Copy the "Client secret"

3. Access the application:
   - Frontend: https://localhost:3000
   - API: http://localhost:5000/api
   - Keycloak: http://localhost:8080
4. Add keycloak host name to the hosts file

127.0.0.1 keycloak #this is needed for internal communication with keycloak within docker compose


5. Shut down the application:
```bash
docker-compose down
docker-compose down -v (to remove volumes)
```

## Development

### Backend
```bash
cd samples\Poc.Api
dotnet run
```
### Yarp
```bash
cd samples\Poc.Yarp
dotnet run
```

YARP is published on host port 5198, and Nginx always proxies to that port. To debug YARP in Visual Studio while the frontend and dependencies run in Compose, stop the Compose YARP container and start the `http` launch profile:

```powershell
docker-compose stop yarp
docker-compose up -d frontend
```

Stop and restart the Visual Studio debug session with the `https` profile so it binds to `0.0.0.0:5198`; an already running process keeps its old binding. Nginx reaches that process through the published host port. To switch back, stop the Visual Studio debug session first, then start the Compose YARP service:

```powershell
docker-compose stop yarp
docker-compose up -d frontend yarp
```

### Frontend
```bash
cd samples\poc-frontend
npm install
npm run dev
```

### Proactive token refresh

Poc.Yarp runs the periodic refresh hosted service by default. Both registration paths use the library's `BackgroundTokenRefreshHostedService`, which can run in a BFF or a separate host application.

Configure the YARP scheduler in `samples/Poc.Yarp/appsettings.json`:

```json
"ExpiringTokensRefreshWorker": {
  "Enabled": true,
  "PollingIntervalInMinutes": "00:01:00"
},
"TokenHandler": {
  "AccessTokenOptions": {
    "RefreshBeforeExpirationInMinutes": "00:05:00"
  },
  "RefreshTokenOptions": {
    "AbsoluteExpirationInMinutes": "08:00:00"
  }
}
```

Poc.Yarp binds its settings in the host and passes them explicitly to the worker.

```csharp
builder.Services.AddExpiringTokensRefreshWorker(options =>
{
    options.BackgroundRefreshOptions = backgroundRefreshOptions;
    options.AccessTokenOptions = accessTokenOptions;
    options.RefreshTokenOptions = refreshTokenOptions;
    options.CacheOptions.RedisConnectionString = redisConnectionString;
    options.ConfigureOidcOptions = oidc =>
    {
        oidc.Authority = keycloakOptions.Authority;
        oidc.ClientId = keycloakOptions.ClientId;
        oidc.ClientSecret = keycloakOptions.ClientSecret;
    };
});
```

When both registrations are used in a BFF, they share the refresh infrastructure. Pass the same Redis, identity provider and token lifetime settings to both. BFF hosts can also enable the scheduler inside their `AddTokenHandler` configuration callback:

```csharp
options.BackgroundRefreshOptions.Enabled = true;
options.BackgroundRefreshOptions.PollingIntervalInMinutes = TimeSpan.FromMinutes(1);
```

The flag defaults to false. The BFF and its hosted worker share the same Redis, OIDC, refresh window and absolute expiration settings.

Set `options.RefreshTokenOptions.AbsoluteExpirationInMinutes = TimeSpan.FromHours(8)` to limit a session to eight hours from login, including any token refreshes. The default `TimeSpan.Zero` disables the limit. The deadline is recorded at login and survives refresh token rotation. At or after that deadline, a request returns 401 and the first request or background refresh check removes the token, ticket and session index entry and attempts to revoke the latest refresh token. Revocation is best effort, and its failure does not prevent local removal. When the option is enabled, existing sessions without a deadline are expired on their first request or refresh check and require a new login.

With absolute expiration disabled, cached token responses are retained through access-token expiration plus five minutes for refresh retries. Each successful refresh resets that cache lifetime. Sessions with a deadline retain their token response until cleanup so the refresh token is still available for revocation. Keep a proactive scheduler running if idle sessions must be cleaned up promptly.

To run refresh in a separate process, reference the token handler library from your own .NET host and register the same extension:

```csharp
using AppForeach.TokenHandler.Configuration;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
var redisConnectionString = builder.Configuration["Redis:ConnectionString"]!;
var authority = builder.Configuration["Keycloak:Authority"];
var clientId = builder.Configuration["Keycloak:ClientId"];
var clientSecret = builder.Configuration["Keycloak:ClientSecret"];

builder.Services.AddExpiringTokensRefreshWorker(options =>
{
    options.BackgroundRefreshOptions.Enabled = true;
    options.BackgroundRefreshOptions.PollingIntervalInMinutes = TimeSpan.FromMinutes(1);
    options.AccessTokenOptions.RefreshBeforeExpirationInMinutes = TimeSpan.FromMinutes(5);
    options.RefreshTokenOptions.AbsoluteExpirationInMinutes = TimeSpan.FromHours(8);
    options.CacheOptions.RedisConnectionString = redisConnectionString;
    options.ConfigureOidcOptions = oidc =>
    {
        oidc.Authority = authority;
        oidc.ClientId = clientId;
        oidc.ClientSecret = clientSecret;
    };
});
await builder.Build().RunAsync();
```

Supply the Redis connection string, OIDC authority and client credentials from your host's chosen settings source. The worker extension accepts the same options callback as `AddTokenHandler` and registers its own refresh infrastructure. Its polling interval defaults to one minute and refresh window defaults to five minutes. Set the absolute expiration duration to the same value as the BFF so both expire legacy sessions. Stored deadlines are enforced by both deployments. Set `ExpiringTokensRefreshWorker__Enabled=false` on YARP when using a separate scheduler with the same session store to avoid redundant refresh runs. Enable flags apply at startup.

#### Controlled time in the sample

`samples/Poc.TimeMachine` provides a clock and polling delay override for Poc.Yarp. Docker Compose enables TimeMachine by default. Set `TimeMachine__Enabled=false` before starting Compose to disable it. When running Poc.Yarp directly, set `TimeMachine__Enabled=true` to enable it. In an enabled sample, the direct BFF origin (`https://localhost:5198` in Compose) accepts these requests:

| Method | Path | Behavior |
| --- | --- | --- |
| GET | `/TimeMachine/time` | Read effective UTC time, whether it is overridden, and the next pending delay deadline. |
| PUT | `/TimeMachine/time` | Fix time at the supplied JSON datetime, for example `{"utcNow":"2026-12-23T12:30:00Z"}`. Advancing past a pending delay wakes the refresh worker. |
| DELETE | `/TimeMachine/time` | Restore system time and normal polling. |

The clock is shared by the sample host's sessions. Use it for controlled development and [E2E testing](docs/E2E-TESTING.md). Keycloak, Redis retention, authentication and downstream APIs use their actual clocks.

## Token service and session storage

`ITokenService.GetAccessToken(sessionId, cancellationToken)` handles access-token lookup and session expiration. Hosts can override it by registering their implementation before `AddTokenHandler`.

To create a token session, call `ITokenStorageService.StoreAsync(tokenResponse, cancellationToken)`. It returns the generated session ID after saving the token response. Use the overload that takes a session ID when updating existing tokens. Custom token storage implementations must support both overloads. Ticket bytes are stored separately through `ITicketStorageService`, keyed by that same session ID. Code that previously called `StoreTicketAsync` or `GetTicketAsync` on `ITokenStorageService` must migrate to `ITicketStorageService.StoreAsync` or `ITicketStorageService.GetAsync`; ticket removal and session removal are coordinated by the library.

The Redis session payload format is a pre-production replacement. After upgrading, users may need to sign in again; deploy compatible BFF and worker instances together. Keep the same Data Protection key ring and application name so existing cookies and protected tickets remain readable.

`ICacheService` is the common typed and byte-oriented storage contract. Its default implementation uses the configured Redis-backed `IDistributedCache`; token responses are JSON values under `token-handler:token:<session-id>`, protected ticket bytes remain under `token-handler:ticket:<session-id>`, and the session index remains under `token-handler:sessions`. Custom caches must implement `SetUntilRemovedAsync` when absolute expiration is enabled.

The default Redis-backed `ISessionLockService` uses `AcquireLockAsync` and `AcquireIndexLockAsync` for operations that require the lock, including login and logout. Both wait up to five seconds and throw `SessionLockUnavailableException` if acquisition times out. The refresh worker uses `TryAcquireLockAsync` to skip busy sessions. Storage writes use the index lock with the same five-second timeout. Direct construction of `TokenService`, `LogoutEndpoint`, `SessionStore` and `TokenStorageService` requires an `ISessionLockService` instance.

Dispose an acquired `ISessionLockHandle` with `await using`, pass its cancellation token to protected operations, and check cancellation before returning. The handle releases the lock on disposal and signals cancellation if the caller cancels or lock ownership is lost. Hosts can replace `ISessionLockService` when registering the token handler.

```csharp
await using var sessionLock = await sessionLocks.TryAcquireLockAsync(sessionId, cancellationToken);
if (sessionLock is not null)
{
    var tokens = await tokenStorage.GetAsync(sessionId, sessionLock.CancellationToken);
    sessionLock.CancellationToken.ThrowIfCancellationRequested();
}
```

The cross-provider storage tests use a shared in-process distributed-cache and lock test backend, so the suite does not require Redis or another external service:

```shell
dotnet test tests/AppForeach.TokenHandler.Tests --filter "FullyQualifiedName~SharedSessionStorageTests"
```

CI runs this coverage as part of the full suite without provisioning Redis.

## Architecture

- Frontend (React + TypeScript) runs on port 3000
- YARP reverse proxy runs on port 5198
- Backend API runs on port 8080 (internal) 
- Keycloak runs on port 8080
- PostgreSQL runs on port 5432 (internal) 


## Sequence Diagram of the Flow

```mermaid

sequenceDiagram
    participant Browser as Frontend #40;React#41;
    participant YARP as BFF/YARP Proxy
    participant TokenHandler as Token Handler Middleware
    participant Cache as Redis distributed cache
    participant Keycloak as Keycloak #40;IdP#41;
    participant API as Backend API
    participant Worker as Background Refresh Service

    Note over Browser,API: Initial Authentication Flow
    
    Browser->>YARP: 1. Access protected resource
    YARP->>TokenHandler: 2. Check authentication
    TokenHandler->>Browser: 3. Redirect to /Account/Login
    Browser->>YARP: 4. GET /Account/Login
    YARP->>Keycloak: 5. OIDC Authorization Request
    Keycloak->>Browser: 6. Login page
    Browser->>Keycloak: 7. Submit credentials
    Keycloak->>YARP: 8. Authorization code #40;callback#41;
    
    Note over YARP,Keycloak: Authorization code redemption
    YARP->>Keycloak: 9. Exchange code for tokens<br/>#40;OnAuthorizationCodeReceived#41;
    Keycloak->>YARP: 10. Access + Refresh tokens
    
    Note over YARP,Cache: Token Storage
    YARP->>Cache: 11. Store tokens and ticket under session-id<br/>#40;TokenHandlerOpenIdConnectEvents + SessionStore#41;
    YARP->>Browser: 12. Set one protected opaque session-id cookie<br/>#40;HttpOnly, Secure, SameSite=Lax#41;
    YARP->>Browser: 13. Redirect to original URL

    Note over Browser,API: Subsequent API Calls

    Browser->>YARP: 14. API request with session-id cookie
    YARP->>TokenHandler: 15. SessionTokenMiddleware authenticates cookie ticket
    TokenHandler->>Cache: 16. Retrieve ticket and tokens by session-id
    Cache->>TokenHandler: 17. Return OAuthTokenResponse
    TokenHandler->>TokenHandler: 18. Add Authorization: Bearer {#35;access_token{#35;}
    TokenHandler->>API: 19. Proxied request with Bearer token
    API->>API: 20. Validate JWT token
    API->>TokenHandler: 21. API response
    TokenHandler->>Browser: 22. Response #40;without tokens#41;

    Note over Cache,Keycloak: Proactive token refresh
    Worker->>Cache: 23. Find tokens nearing expiry
    Worker->>Keycloak: 24. Refresh token request
    Keycloak->>Worker: 25. New tokens
    Worker->>Cache: 26. Update cached tokens

```

## Token handler logging

Filter categories under `AppForeach.TokenHandler` at Information for normal operation. Use event names or numeric IDs in dashboards. RequestUnauthorized (1000) includes Reason and personal data at Information level. Sub, Name and Surname come from the request principal and default to unknown when unavailable. SessionCreated (1001), LogoutCompleted (1002) and SessionExpired (1003) record local outcomes. TokenRefreshSucceeded (1004) follows persistence. TokenRefreshFailed (1005) records failures. WorkerStarted and WorkerStopped (1006–1007) surround normal operation. Enable Debug for login and storage fallback decisions. Move failure alerts from Warning to Error.

Unauthorized events include the activity trace ID or the request identifier as a fallback. Keep framework and HTTP client logs under separate filters because their providers can include request details.

### Constructor migration

Both registration paths resolve the singleton SessionLifecycle and typed loggers automatically. Direct callers supply an ILogger for the concrete class. For example, with an ILoggerFactory named loggerFactory and the existing TokenService dependencies:

```csharp
var lifecycle = new SessionLifecycle(loggerFactory.CreateLogger<SessionLifecycle>());
var keycloak = serviceProvider.GetRequiredService<IKeycloakClient>();
var service = new TokenService(tokenStorage, keycloak, options,
    dateTimeProvider, sessionLocks, lifecycle, loggerFactory.CreateLogger<TokenService>(), sessionService);
```

Pass the typed logger after the lock service in SessionStore and TokenStorageService, before optional parameters. SessionTokenMiddleware takes its typed logger last. Tests can pass `NullLogger<T>.Instance` from Microsoft.Extensions.Logging.Abstractions.
