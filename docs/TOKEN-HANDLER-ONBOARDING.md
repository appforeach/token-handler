# TokenHandler onboarding

A one-page start for working on `AppForeach.TokenHandler`. Terms are defined in [GLOSSARY.md](GLOSSARY.md). Token exchange is a separate library and is only mentioned where it touches the token handler.

## 1. The idea

The browser never sees an OAuth token. It holds only an opaque `session-id` cookie. The BFF (a YARP host) keeps the tokens in Redis and swaps the cookie for `Authorization: Bearer <access token>` on every proxied request, refreshing the token when it is about to expire.

```
Browser ──cookie: session-id──▶ YARP + TokenHandler ──Bearer <access token>──▶ API
                                      │  ▲
                              lookup / refresh
                                      ▼  │
                                Redis (tokens)  ◀── BackgroundWorker refreshes expiring tokens
```

## 2. Code map

All paths are under `src/AppForeach.TokenHandler/` unless stated otherwise.

| What | Where |
|---|---|
| Entry points `AddTokenHandler`, `UseTokenHandler`, `AddExpiringTokensRefreshInfrastructure`; the login hook `OnTokenValidated` | [Extensions/ConfigurationExtensions.cs](../src/AppForeach.TokenHandler/Extensions/ConfigurationExtensions.cs) |
| Options: `Authority`, `ClientId`, `ClientSecret`, `RefreshBeforeExpirationInMinutes`, `RedisConnectionString`, `AdditionalScopes` | [Extensions/TokenHandlerOptions.cs](../src/AppForeach.TokenHandler/Extensions/TokenHandlerOptions.cs) |
| Cookie → bearer swap, inline refresh | [Middleware/AuthenticationHeaderSubstitutionMiddleware.cs](../src/AppForeach.TokenHandler/Middleware/AuthenticationHeaderSubstitutionMiddleware.cs) |
| `MapTokenHandlerEndpoints`, `TokenHandlerEndpointOptions` (route prefix and paths) | [Extensions/TokenHandlerEndpointRouteBuilderExtensions.cs](../src/AppForeach.TokenHandler/Extensions/TokenHandlerEndpointRouteBuilderExtensions.cs) |
| `/TokenHandler/authorize`, `/TokenHandler/logout`, `/TokenHandler/userinfo` handlers | [Endpoints/TokenHandlerEndpoints.cs](../src/AppForeach.TokenHandler/Endpoints/TokenHandlerEndpoints.cs) |
| Tokens and the session index in Redis | [Services/Token Storage/TokenStorageService.cs](../src/AppForeach.TokenHandler/Services/Token%20Storage/TokenStorageService.cs) |
| `ShouldRefresh` / `RefreshAsync` (`grant_type=refresh_token`) | [Services/Token Refresh/TokenRefreshService.cs](../src/AppForeach.TokenHandler/Services/Token%20Refresh/TokenRefreshService.cs) |
| Refresh pass over all sessions | [Services/Expiring Tokens Refresh/ExpiringTokensRefreshService.cs](../src/AppForeach.TokenHandler/Services/Expiring%20Tokens%20Refresh/ExpiringTokensRefreshService.cs), run by [src/AppForeach.TokenHandler.BackgroundWorker](../src/AppForeach.TokenHandler.BackgroundWorker/ExpiringTokensRefreshWorker.cs) |
| Reference host | [samples/Poc.Yarp/Program.cs](../samples/Poc.Yarp/Program.cs) |
| Ignore: replaced controllers, kept for reference and not routed (`[NonController]`) | `Controllers/LegacyTokenHandlerController.cs`, `Controllers/LegacyRawTokenHandlerController.cs` |

## 3. Run it locally

### For debugging

```powershell
docker-compose up -d keycloak redis postgres
dotnet run --project samples/Poc.Api
dotnet run --project samples/Poc.Yarp
dotnet run --project src/AppForeach.TokenHandler.BackgroundWorker
```

### For Demo

```powershell
docker compose up
```

## 4. Wire it into a YARP host

```csharp
builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));

builder.Services.AddTokenHandler(options =>
{
    var keycloak = builder.Configuration.GetSection("Keycloak");
    options.Authority = keycloak["Authority"]!;      // http://localhost:8080/realms/poc
    options.ClientId = keycloak["ClientId"]!;        // bff
    options.ClientSecret = keycloak["ClientSecret"]!;
    options.AdditionalScopes = keycloak.GetSection("AdditionalScopes").Get<List<string>>() ?? [];
    options.RedisConnectionString = builder.Configuration["Redis:ConnectionString"] ?? "localhost:6379";
});

var app = builder.Build();
app.UseRouting();
app.UseAuthorization();           // after UseRouting: enforces the endpoints' AllowAnonymous / RequireAuthorization
app.UseTokenHandler();            // before MapReverseProxy: sets the Authorization header YARP forwards
app.MapTokenHandlerEndpoints();   // /TokenHandler/authorize, /logout, /userinfo
app.MapReverseProxy();
```

- `MapTokenHandlerEndpoints` takes an optional callback to change the route prefix and paths (`TokenHandlerEndpointOptions`, default `/TokenHandler` + `authorize`, `logout`, `userinfo`), and returns the route group for host conventions such as `.RequireAuthorization(...)`. Authorize and logout allow anonymous access, so they work under a fallback authorization policy; authorization added to the group applies to userinfo only. Conventions that act through middleware (`.RequireCors(...)`, `.RequireRateLimiting(...)`) need that middleware after `UseRouting()`; Poc.Yarp's `UseCors()` runs before it and applies the default policy to every request. Their fixed path segments win over YARP's `/{**catch-all}` route. The host doesn't need `AddControllers()`, but `AddTokenHandler` no longer registers MVC or CORS services for it either: call `AddControllers()` / `AddCors()` if the host uses them.

- No `UseAuthentication()` needed: `WebApplication` adds it because `AddTokenHandler` registers authentication (cookie scheme `Cookies`, OIDC scheme `oidc`). It adds `UseAuthorization` too, but a host that calls `UseRouting()` itself, like this one, gets it in front of routing, where no endpoint is known yet. So call `app.UseAuthorization()` after `app.UseRouting()`: without it a policy on the token handler endpoints fails every request ("contains authorization metadata, but a middleware was not found"), and a fallback policy blocks `/TokenHandler/authorize`.
- `AddSession` / `UseSession` in Poc.Yarp are not used by the token handler.
- Token exchange is optional and separate (`AddTokenExchange` + `.AddTokenExchangeTransform()`, see the [README](../README.md#token-exchange)). Without it, list the APIs' audience scopes in `Keycloak:AdditionalScopes` (e.g. `["api-audience"]`), or the API rejects the token with `The audience '(null)' is invalid`.

**Keycloak client for the BFF** (copy `bff` from `.keycloak/realms/poc-realm.json`):

- Confidential client with Standard flow (authorization code) enabled.
- Valid redirect URIs include `<bff origin>/signin-oidc` (`bff` allows `http://localhost:5198/*` and, for Poc.Yarp's `https` launch profile, `https://localhost:7064/*`).
- Every scope in `AdditionalScopes` is one of the client's optional client scopes.

**Frontend contract**

| Action | How |
|---|---|
| Log in | Full-page navigation to `<bff>/TokenHandler/authorize` |
| Call an API | `fetch('<bff>/...', { credentials: 'include' })` |
| Log out | Navigate to (GET) or post to `<bff>/TokenHandler/logout` |
| Scripts, `.http` files, Postman | Header `Authorization: Bearer <session-id>`; it wins over the cookie |

## 5. What happens at runtime

**Login.** `/TokenHandler/authorize` → OIDC challenge (code flow) → Keycloak → `/signin-oidc` → `OnTokenValidated` creates a GUID session id, stores the tokens and sets the `session-id` cookie (HttpOnly, Secure) → redirect to http://localhost:3000.

**Every request** (`AuthenticationHeaderSubstitutionMiddleware`):

1. Session id = the value of `Authorization: Bearer …` if present, else the `session-id` cookie.
2. Not in the cache → the request passes through untouched.
3. Found → `Authorization` is replaced with `Bearer <access token>`.
4. The access token expires within `RefreshBeforeExpirationInMinutes` (default 5 min) → it is refreshed and stored first. If the refresh fails, the header stays as it came in and the API answers 401.

**Storage** (Redis, key prefix `TokenHandler_`):

| Key | Content | TTL |
|---|---|---|
| `TokenHandler_<session-id>` | Redis hash; the tokens are in field `data` (HybridCache payload) | 5 min after the last write (HybridCache's default) |
| `TokenHandler_token-handler:sessions` | Hash; field `data` holds a JSON array of all session ids, which the worker iterates | none |

Reads don't extend the TTL; only a refresh writes the entry again. Hence:

> **Run the worker.** Without it, a `bff` session (10-minute access token) is gone about 5 min after login, before the inline refresh would start. The worker (polls every 1 min, refreshes tokens with less than 8 min left) refreshes each token 2–3 min after it is issued, which resets the TTL. If you change the token lifespan or the worker settings, keep *token lifespan − refresh window + polling interval < 5 min*.

A session ends when its refresh token stops working (Keycloak session timeouts): the worker logs `Token refresh failed for session …` and the entry expires within 5 min.

**Logout** removes the session from Redis and the index, deletes the cookie and signs out of the cookie scheme.

## 6. Debugging

**Breakpoints**

| Question | Where |
|---|---|
| Did login store a session? | `OnTokenValidated` in `ConfigurationExtensions.cs` |
| Which token goes downstream? | `AuthenticationHeaderSubstitutionMiddleware.InvokeAsync`: look at `sessionToken` and `tokenResponse.AccessToken` |
| Why did a refresh fail? | `TokenRefreshService.RefreshAsync`: it returns `null` on any failure, so inspect `response` (status and body) |
| What does the worker do? | `ExpiringTokensRefreshService.HandleAsync` |

**Logs**

- The middleware logs nothing. The OIDC events write with `Debug.WriteLine`, which shows only in the IDE's Output window under the debugger.
- Login problems: in Poc.Yarp's `appsettings.Development.json`, set `"Microsoft.AspNetCore.Authentication": "Debug"` under `Logging:LogLevel`.
- Worker: set `"AppForeach.TokenHandler": "Debug"`; it logs the session count, each skip and refresh, and refresh failures.

**Find the session id**: browser DevTools → Application → Cookies → `http://localhost:5198` → `session-id`. Replay a call without the browser:

```http
GET http://localhost:5198/weatherforecast
Authorization: Bearer <session-id>
```

**Look at Redis**

```powershell
docker-compose exec redis redis-cli --scan --pattern "TokenHandler_*"
```

```powershell
$sid = "<session-id from the cookie>"
docker-compose exec redis redis-cli ttl "TokenHandler_$sid"     # seconds left; -2 = gone
docker-compose exec redis redis-cli del "TokenHandler_$sid"     # simulate an expired session
```

```powershell
docker-compose exec redis redis-cli hget TokenHandler_token-handler:sessions data
```

**Look at the access token**: copy `tokenResponse.AccessToken` at the middleware breakpoint and decode it (jwt.io decodes in the browser). Check `aud`, `scope`, `exp` and `iss`. The login redirect uses pushed authorization requests (PAR), so the Keycloak URL shows only a `request_uri`; read the granted scopes from the token's `scope` claim instead.

**Symptoms**

| Symptom | Cause / check |
|---|---|
| API 401 with `Bearer error="invalid_token"` and no description, or a bare `Bearer` challenge | Session not found (expired, deleted, wrong cookie), so the session id or nothing was forwarded. Check the key's `ttl`. |
| API 401 `The audience '(null)' is invalid` | The token lacks the API's audience: exchange is off and `AdditionalScopes` doesn't list it, or the exchange failed (see AGENTS.md → *Token exchange*). |
| `The issuer '…' is invalid` | Keycloak reached under two host names. Compose pins `KC_HOSTNAME`; keep it. |
| Logged in, then 401 after about 5 min | The worker isn't running (§5). |
| Worker logs `Token refresh failed` | Refresh token expired, or wrong client secret. |
| Frontend calls arrive without the cookie | `credentials: 'include'` is missing, or the BFF runs on plain http under a host other than `localhost` (the cookie is `Secure`). |
| Keycloak rejects the login with a `redirect_uri` error (with .NET's pushed authorization requests it shows up as an `OpenIdConnectProtocolException` on the BFF's error page) | `<bff origin>/signin-oidc` isn't in the client's Valid redirect URIs. The realm JSON is imported only once, so a Keycloak that already has the realm needs the URI added in the admin console (or `docker-compose down -v`). |
| After logout, login doesn't ask for a password | Expected today, see §7. |

## 7. Known gaps

- **Session lifetime is HybridCache's 5-minute default.** No explicit expiry is set, so only the worker keeps sessions alive.
- **Logout doesn't end the Keycloak session.** The final `Redirect("/")` in `TokenHandlerEndpoints.Logout` replaces the end-session redirect set by `SignOutAsync("oidc")` (the response is `Location: /`). That `/` is on the BFF, so YARP forwards it to the API.
- **`returnUrl` is ignored.** `OnTokenValidated` sets the post-login redirect to `ProtocolMessage.RedirectUri ?? "http://localhost:3000"`, and Keycloak's authorization response carries no `redirect_uri`.
- **Single-instance index.** The session index is guarded by an in-process lock only; several BFF instances can lose index entries, and the worker then never refreshes those sessions.
- **Hardcoded:** `RequireHttpsMetadata = false`, the cookie name `session-id` (a mutable static field), no explicit `SameSite` on the cookie.

## 8. Tests

```powershell
dotnet test tests/AppForeach.TokenHandler.Tests
```

```powershell
dotnet test tests/AppForeach.TokenHandler.BackgroundWorker.Tests
```

xUnit + Moq, unit tests only: no Redis or Keycloak needed. The test folders mirror the source (`Middleware/`, `Services/`, `Controllers/`, `Extensions/`).

## 9. Read next

- [AGENTS.md](../AGENTS.md): full architecture notes and configuration gotchas.
- [GLOSSARY.md](GLOSSARY.md): domain terms.
- [README.md](../README.md): the sequence diagram and token exchange setup.
