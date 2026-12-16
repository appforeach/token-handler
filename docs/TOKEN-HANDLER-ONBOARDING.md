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
| OIDC options: authority, client credentials, scopes, and callback paths | `TokenHandlerOptions.ConfigureOidcOptions` (`Action<OpenIdConnectOptions>`) |
| Infrastructure and session cookie options: refresh window, Redis connection, session cookie name, and cookie attributes/lifetime | `TokenHandlerOptions.CookieOptions` and `TokenHandlerOptions.AuthenticationCookieName` |
| Opaque cookie → server-side ticket/session → bearer swap, inline refresh | [Middleware/SessionTokenMiddleware.cs](../src/AppForeach.TokenHandler/Middleware/SessionTokenMiddleware.cs), [Services/SessionStore.cs](../src/AppForeach.TokenHandler/Services/SessionStore.cs) |
| `TokenHandlerEndpointOptions` (route prefix and paths, and their validation) | [Options/TokenHandlerEndpointOptions.cs](../src/AppForeach.TokenHandler/Options/TokenHandlerEndpointOptions.cs) |
| How `UseTokenHandler` maps the endpoints | [Extensions/TokenHandlerEndpointRouteBuilderExtensions.cs](../src/AppForeach.TokenHandler/Extensions/TokenHandlerEndpointRouteBuilderExtensions.cs) |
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
    options.ConfigureOidcOptions = oidcOptions =>
    {
        oidcOptions.Authority = keycloak["Authority"];      // http://localhost:8080/realms/poc
        oidcOptions.ClientId = keycloak["ClientId"];        // bff
        oidcOptions.ClientSecret = keycloak["ClientSecret"];
        oidcOptions.RequireHttpsMetadata = !builder.Environment.IsDevelopment(); // Local Keycloak uses HTTP.
        foreach (var scope in keycloak.GetSection("AdditionalScopes").Get<List<string>>() ?? [])
        {
            oidcOptions.Scope.Add(scope);
        }
        oidcOptions.CallbackPath = "/gateway/signin-oidc";
        oidcOptions.SignedOutCallbackPath = "/gateway/signout-callback-oidc";
    };
    options.CookieOptions.ExpireTimeSpan = TimeSpan.FromDays(30);
    options.CookieOptions.SlidingExpiration = true;
    // The session cookie name is configured separately with options.AuthenticationCookieName.
    options.CacheOptions.RedisConnectionString = builder.Configuration["Redis:ConnectionString"] ?? string.Empty;
    // Endpoint routes; defaults /TokenHandler + authorize, logout, userinfo.
    options.EndpointOptions.AuthorizePath = "/authorize";
    // Where the browser ends up after logout (default "/"); a local path or an absolute http(s) URL.
    options.PostLogoutRedirectUri = builder.Configuration["FrontEnd:RedirectAfterLogout"] ?? "/";
});

`Authority`, `ClientId`, and `ClientSecret` are required. The callback configures named `"oidc"` scalar options after library defaults, so host values override defaults. The token handler then installs its own `OpenIdConnectEvents` class; event callbacks assigned by the host through `ConfigureOidcOptions` are replaced. Missing OIDC settings are reported when the named options are resolved. Set `Redis:ConnectionString` explicitly as well; resolving `TokenHandlerOptions` fails if it is absent or whitespace. Neither OIDC nor Redis configuration has a placeholder fallback. The refresh worker sets the same `ConfigureOidcOptions` property from its Keycloak configuration and reads the resulting named options without registering authentication.

The single opaque authentication cookie uses `TokenHandlerOptions.AuthenticationCookieName` (default `session-id`). Its protected value resolves to a server-side authentication ticket whose token session ID is the same key used by token storage. Cookie attributes and lifetime are set through `TokenHandlerOptions.CookieOptions`: `HttpOnly`, `Secure`, and `SameSite=Lax` default to true, true, and Lax; sliding expiration defaults to enabled; ticket expiry defaults to 14 days; and `MaxAge` defaults to `ExpireTimeSpan`. Hosts can configure these values in the `AddTokenHandler` callback. Hosts that used the former `ConfigurationExtensions.AuthenticationCookieName` field should set `options.AuthenticationCookieName` there instead.

The BFF also stores the ASP.NET Core Data Protection key ring in Redis using `CacheOptions.RedisConnectionString` and `CacheOptions.DataProtectionKeysRedisKey` (default `TokenHandler:DataProtectionKeys`). All instances that need to read each other's cookies must use the same Redis key and Data Protection application name. Redis must have data persistence enabled so restarts do not discard the key ring. Redis persistence does not encrypt key material at rest; protect the Redis service and its network access operationally.

var app = builder.Build();
app.UseRouting();
app.UseAuthorization();           // after UseRouting: enforces the endpoints' anonymous access and userinfo's session policy
app.UseTokenHandler();            // before MapReverseProxy: sets the Authorization header YARP forwards,
                                  // and maps /TokenHandler/authorize, /logout, /userinfo
app.MapReverseProxy();
```

- `UseTokenHandler` maps the token handler endpoints at the routes in `options.EndpointOptions` (`TokenHandlerEndpointOptions`, default `/TokenHandler` + `authorize`, `logout`, `userinfo`); there is no separate mapping call, and hosts can't add their own conventions to these endpoints. Call it once. Bad routes (a null prefix, an empty path, two equal paths) and missing Redis or OIDC settings make it throw `InvalidOperationException` at startup. Authorize and logout allow anonymous access, so they work under a fallback authorization policy. Userinfo requires a token handler session through the `TokenHandlerSession` authentication scheme (`TokenHandlerSessionDefaults`): the configured session cookie (default `session-id`), not the ASP.NET auth cookie or an Authorization Bearer value, and 401 without one; a host fallback policy doesn't apply to it. The session's user carries the claims of the ID token stored for the session, with `preferred_username` as the name and `roles` as roles (the `oidc` scheme's settings). Other methods on the three paths (`POST /authorize`, `GET /logout`, `PUT /logout`, ... ; not OPTIONS) get 405 with an `Allow` header rather than falling through to the proxy. Endpoint names are `TokenHandler.Authorize` etc. for the default prefix and include the prefix otherwise (`TokenHandler[/bff].Authorize`). Poc.Yarp's `UseCors()` runs before `UseRouting()` and applies the default CORS policy to every request, these endpoints included. Their fixed path segments win over YARP's `/{**catch-all}` route. The host doesn't need `AddControllers()`, but `AddTokenHandler` no longer registers MVC or CORS services for it either: call `AddControllers()` / `AddCors()` if the host uses them.

- No `UseAuthentication()` needed: `WebApplication` adds it because `AddTokenHandler` registers authentication (cookie scheme `Cookies`, OIDC scheme `oidc`). It adds `UseAuthorization` too, but a host that calls `UseRouting()` itself, like this one, gets it in front of routing, where no endpoint is known yet. So call `app.UseAuthorization()` after `app.UseRouting()`: without it userinfo's session policy fails every request ("contains authorization metadata, but a middleware was not found"), and a fallback policy blocks `/TokenHandler/authorize`.
- `AddSession` / `UseSession` in Poc.Yarp are not used by the token handler.
- Token exchange is optional and separate (`AddTokenExchange` + `.AddTokenExchangeTransform()`, see the [README](../README.md#token-exchange)). Without it, list the APIs' audience scopes in `Keycloak:AdditionalScopes` (e.g. `["api-audience"]`), or the API rejects the token with `The audience '(null)' is invalid`.

**Keycloak client for the BFF** (copy `bff` from `.keycloak/realms/poc-realm.json`):

- Confidential client with Standard flow (authorization code) enabled.
- Valid redirect URIs include the configured callback path (Poc.Yarp uses `/gateway/signin-oidc`; its client allows `http://localhost:5198/*` and, for the `https` launch profile, `https://localhost:7064/*`).
- Valid post logout redirect URIs include the configured signed-out callback path (Poc.Yarp uses `/gateway/signout-callback-oidc`; the client sets `post.logout.redirect.uris` to `+`, i.e. the same list as the redirect URIs).
- Every scope in `AdditionalScopes` is one of the client's optional client scopes.

**Frontend contract**

| Action | How |
|---|---|
| Log in | Full-page navigation to `<bff>/TokenHandler/authorize` |
| Call an API | `fetch('<bff>/...', { credentials: 'include' })` |
| Log out | Submit a form that posts to `<bff>/TokenHandler/logout` (POST only; GET gets 405, and `fetch` can't follow the redirects through Keycloak) |
| Scripts, `.http` files, Postman | Forward the issued cookie header with the opaque cookie value (default name `session-id`) |

## 5. What happens at runtime

**Login.** `/TokenHandler/authorize` → OIDC challenge (code flow) → Keycloak → the configured OIDC callback (`/signin-oidc` by default; `/gateway/signin-oidc` in Poc.Yarp) → `TokenHandlerOpenIdConnectEvents` creates a GUID session ID and stores the tokens → the cookie handler stores the authentication ticket under that ID and issues one protected opaque cookie → redirect to http://localhost:3000.

**Every request** (`SessionTokenMiddleware`):

1. Cookie authentication resolves the protected cookie to its server-side ticket and session ID (`session-id` by default); Authorization Bearer values are not used as session IDs.
2. No valid ticket or token session → the request receives 401.
3. A valid session → `Authorization` is replaced with `Bearer <access token>`; the opaque cookie is also available to logout and authorization handlers.
4. The access token expires within `RefreshBeforeExpirationInMinutes` (default 5 min) → it is refreshed and stored first. If refresh fails, the request receives 401.

**Storage** (Redis, key prefix `TokenHandler_`):

| Key | Content | TTL |
|---|---|---|
| `TokenHandler_<session-id>` | Redis hash; the tokens are in field `data` (HybridCache payload) | 5 min after the last write (HybridCache's default) |
| `TokenHandler_token-handler:sessions` | Hash; field `data` holds a JSON array of all session ids, which the worker iterates | none |

Reads don't extend the TTL; only a refresh writes the entry again. Hence:

> **Run the worker.** Without it, a `bff` session (10-minute access token) is gone about 5 min after login, before the inline refresh would start. The worker (polls every 1 min, refreshes tokens with less than 8 min left) refreshes each token 2–3 min after it is issued, which resets the TTL. If you change the token lifespan or the worker settings, keep *token lifespan − refresh window + polling interval < 5 min*.

A session ends when its refresh token stops working (Keycloak session timeouts): the worker logs `Token refresh failed for session …` and the entry expires within 5 min.

**Logout** authenticates the opaque cookie, removes its ticket and token session from Redis and the session index, deletes the cookie, signs out of the OIDC scheme, and redirects to Keycloak's end-session endpoint with `id_token_hint`. An Authorization Bearer value without a valid session cookie does not identify a BFF session to remove. That ends the Keycloak SSO session; Keycloak then returns to `/signout-callback-oidc`, which redirects to `/`. If Keycloak can't be reached (or advertises no end-session endpoint), local logout still completes, a warning is logged, and the response redirects to `/`; the Keycloak session then survives. The refresh token is not revoked (backlog task 6).

## 6. Debugging

**Breakpoints**

| Question | Where |
|---|---|
| Did login store a session? | `TokenHandlerOpenIdConnectEvents` and `SessionStore` |
| Which token goes downstream? | `SessionTokenMiddleware.InvokeAsync`: inspect the authenticated ticket's session ID and resolved access token |
| Why did a refresh fail? | `TokenRefreshService.RefreshAsync`: it returns `null` on any failure, so inspect `response` (status and body) |
| What does the worker do? | `ExpiringTokensRefreshService.HandleAsync` |

**Logs**

- The middleware logs nothing. The OIDC events write with `Debug.WriteLine`, which shows only in the IDE's Output window under the debugger.
- Login problems: in Poc.Yarp's `appsettings.Development.json`, set `"Microsoft.AspNetCore.Authentication": "Debug"` under `Logging:LogLevel`.
- Worker: set `"AppForeach.TokenHandler": "Debug"`; it logs the session count, each skip and refresh, and refresh failures.

**Find the session id**: browser DevTools → Application → Cookies → `http://localhost:5198` → `session-id`. Replay a call without the browser:

```http
GET http://localhost:5198/weatherforecast
Cookie: session-id=<session-id>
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
| API 401 with `Bearer error="invalid_token"` and no description, or a bare `Bearer` challenge | The BFF did not inject a stored access token (missing or stale session cookie, or missing token entry). Check the cookie and the key's `ttl`. |
| API 401 `The audience '(null)' is invalid` | The token lacks the API's audience: exchange is off and `AdditionalScopes` doesn't list it, or the exchange failed (see AGENTS.md → *Token exchange*). |
| `The issuer '…' is invalid` | Keycloak reached under two host names. Compose pins `KC_HOSTNAME`; keep it. |
| Logged in, then 401 after about 5 min | The worker isn't running (§5). |
| Worker logs `Token refresh failed` | Refresh token expired, or wrong client secret. |
| Frontend calls arrive without the cookie | `credentials: 'include'` is missing, or the BFF runs on plain http under a host other than `localhost` (the cookie is `Secure`). |
| Keycloak rejects the login with a `redirect_uri` error (with .NET's pushed authorization requests it shows up as an `OpenIdConnectProtocolException` on the BFF's error page) | `<bff origin>/signin-oidc` isn't in the client's Valid redirect URIs. The realm JSON is imported only once, so a Keycloak that already has the realm needs the URI added in the admin console (or `docker-compose down -v`). |
| Logout ends on Keycloak's "Invalid redirect uri" page | `<bff origin>/signout-callback-oidc` isn't in the client's Valid post logout redirect URIs (the realm JSON sets `+`; an older imported realm needs it set in the admin console). |
| After logout, login doesn't ask for a password | Keycloak wasn't reached at logout: look for the BFF warning "Signing out at the identity provider failed". |
| Logout answers 405 | It was a GET (a link or `window.location`). Logout is POST-only: submit a form. |

## 7. Known gaps

- **Session lifetime is HybridCache's 5-minute default.** No explicit expiry is set, so only the worker keeps sessions alive.
- **`returnUrl` is ignored.** `OnTokenValidated` sets the post-login redirect to `ProtocolMessage.RedirectUri ?? "http://localhost:3000"`, and Keycloak's authorization response carries no `redirect_uri`. `/TokenHandler/authorize` already accepts only local paths (`/...`) as `returnUrl`, so honouring it later won't create an open redirect.
- **Single-instance index.** The session index is guarded by an in-process lock only; several BFF instances can lose index entries, and the worker then never refreshes those sessions.
- **The access token outlives logout.** Logout revokes the refresh token, but the APIs validate the access token locally, so it works until it expires; keep Keycloak's access-token lifespan short.
- **No antiforgery token on logout.** The `SameSite=Lax` session cookie isn't sent on a cross-site POST, but a page on the same site (another port or subdomain) can still log a user out.
- **Development-only:** `RequireHttpsMetadata = false` in the sample host. The session cookie name and attributes are configurable through `TokenHandlerOptions`.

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
