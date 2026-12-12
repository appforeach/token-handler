# Backlog

## 1. Restructure `TokenHandlerOptions` into grouped options

**From:** [TokenHandlerOptions.cs:5](../src/AppForeach.TokenHandler/Extensions/TokenHandlerOptions.cs) (IdpOptions, RefreshToken Options, Caching Options, OIDC Options acr_values) and [ITokenStorageService.cs:9](../src/AppForeach.TokenHandler/Services/Token%20Storage/ITokenStorageService.cs) (Storage Options).

**Now:** one flat class holds the IdP settings (`Authority`, `ClientId`, `ClientSecret`, `Realm`), the refresh window, the Redis connection string and `AdditionalScopes`. Everything else is hard-coded in `AddTokenHandler`: `RequireHttpsMetadata = false`, the callback path, the `openid`/`profile` scopes, the name and role claim types, and the Redis `InstanceName`. `AddExpiringTokensRefreshInfrastructure` copies fields one by one into `services.Configure<TokenHandlerOptions>` and leaves out `RedisConnectionString` and `AdditionalScopes`, so `IOptions<TokenHandlerOptions>` doesn't match what the host configured. Each host maps `Keycloak:*` by hand. Tokens are stored with `HybridCache.SetAsync` and no entry options, so their lifetime is whatever HybridCache's default is.

**Do:**
- Group into sub-options, for example `Idp` (authority, client id/secret, realm), `Oidc` (scopes, `acr_values`, `prompt`, `RequireHttpsMetadata`, callback path, claim types), `Refresh` (refresh window; decide what else "refresh token options" should hold), `Storage` (Redis connection string, instance name, token entry lifetime, session index key).
- Register the options once (bind a configuration section and/or one configure callback) instead of copying fields, so every consumer sees the same values.
- Send `acr_values` and similar parameters from the OIDC options (e.g. in `OnRedirectToIdentityProvider`).
- Set the token entry lifetime explicitly, tied to the session or refresh-token lifetime.
- `RefreshBeforeExpirationInMinutes` is a `TimeSpan`; consider renaming it, together with the worker's `ExpiringTokensRefreshWorker:RefreshBeforeExpirationInMinutes` key.
- Update README, AGENTS.md and GLOSSARY.md for any changed configuration keys.

**Done when:** the samples and the worker configure everything through the new shape, nothing a host might need to change is hard-coded in `AddTokenHandler`, and tests cover binding.

## 2. Session cookie settings

**From:** [ConfigurationExtensions.cs:145](../src/AppForeach.TokenHandler/Extensions/ConfigurationExtensions.cs) (SameSite) and [TokenHandlerOptions.cs:5](../src/AppForeach.TokenHandler/Extensions/TokenHandlerOptions.cs) (Cookie Settings, Sliding ? Absolute Expiration, Cookie Name).

**Now:** `OnTokenValidated` sets the `session-id` cookie with only `HttpOnly` and `Secure`: no `SameSite` (the browser's default applies), no expiry (it is a browser-session cookie), no path or domain. The name is a mutable `public static` field, `ConfigurationExtensions.AuthenticationCookieName`, read by the middleware and the controllers. The server-side session has no lifetime of its own beyond the cache entry and the refresh token.

**Do:**
- Add cookie options: name (default `session-id`; consider the `__Host-` prefix), `SameSite`, path, domain.
- Choose the `SameSite` default and test it with the sample flow (Keycloak redirects back to `/signin-oidc`, then on to the frontend on :3000). `Strict` can leave the cookie off the first request after that cross-site redirect.
- Decide the session lifetime model: sliding (extended on activity, e.g. by the middleware) or absolute (a hard cap, after which refresh stops). The cookie expiry and the cache entry lifetime from task 1 must agree with it.
- Replace the static field with the option.

**Done when:** name, `SameSite` and expiration are configurable with documented defaults, the middleware and the endpoints read the name from options, and tests cover the cookie attributes.

## 3. Report why a token refresh failed

**From:** [ExpiringTokensRefreshService.cs:38](../src/AppForeach.TokenHandler/Services/Expiring%20Tokens%20Refresh/ExpiringTokensRefreshService.cs) ("why failed").

**Now:** `TokenRefreshService.RefreshAsync` returns `null` for every failure: no refresh token, a non-2xx answer from Keycloak, or a body without an access token. HTTP exceptions propagate. The worker logs "Token refresh failed" without a reason and tries again on every poll; the middleware forwards the request without swapping the header.

**Do:**
- Return a result instead of `null`: the new token on success, otherwise a failure kind plus the HTTP status and the OAuth `error` / `error_description`.
- Log the reason in the worker and the middleware.
- Act on permanent failures: on `invalid_grant` (refresh token expired or revoked, or the session ended in Keycloak) remove the session from storage and the index so the worker stops retrying. Keep and retry on transient failures (5xx, network).
- Update `ITokenRefreshService`'s callers and their tests.

**Done when:** every failed refresh logs why, and sessions that can no longer be refreshed are removed.

## 4. Check refresh-token expiry before refreshing

**From:** [TokenRefreshService.cs:37](../src/AppForeach.TokenHandler/Services/Token%20Refresh/TokenRefreshService.cs) ("check refresh token expiry/validity").

**Now:** `ShouldRefresh` looks only at the access token's `exp`. A session whose refresh token has expired (Keycloak's SSO Session Idle/Max) still counts as "should refresh", so every request and every poll posts a refresh that cannot succeed. `refresh_expires_in` is parsed into `OAuthTokenResponse.RefreshExpiresIn` but dropped when the result is converted to the stored `OpenIdConnectMessage`, and the value from the login response is never kept.

**Do:**
- Keep the refresh token's absolute expiry with the session, computed from `refresh_expires_in` at login and on every refresh (0 means it does not expire, as with offline tokens). Keycloak's refresh tokens are JWTs whose `exp` could be read instead, but the spec treats them as opaque.
- Don't attempt a refresh when the refresh token has expired; treat the session as ended (same removal as task 3).
- Consider replacing the `bool` with a three-way answer: valid, refresh, expired.

**Done when:** expired refresh tokens no longer trigger refresh calls, with tests for an expired, a valid and a non-expiring refresh token.

## 5. Token provider abstraction

**From:** [ITokenStorageService.cs:6](../src/AppForeach.TokenHandler/Services/Token%20Storage/ITokenStorageService.cs) ("Token Provider/Service - proxy abstraction").

**Now:** `AuthenticationHeaderSubstitutionMiddleware` puts storage and refresh together itself (get, `ShouldRefresh`, `RefreshAsync`, store), and the worker repeats the same steps. Anything else that needs the user's access token (a YARP transform, an `HttpClient` handler, logout) would have to repeat them again. When the inline refresh fails, the middleware leaves `Authorization` untouched, so a request that arrived with `Bearer <session id>` goes downstream with the session id as its bearer token.

**Do:**
- Add a provider, e.g. `IAccessTokenProvider.GetAsync(sessionId)`, that returns a valid access token (refreshing and storing it when needed) or a failure result.
- Use it from the middleware and the worker.
- Decide what the middleware does when the provider fails, instead of forwarding the session id.
- Consider a per-session lock in the provider: two parallel requests for the same session both refresh with the same refresh token, and with refresh-token rotation in Keycloak the second one fails.

**Done when:** one place owns the get-or-refresh logic, the middleware and the worker go through it, and it has tests.

## 6. Logout: revoke tokens and end the Keycloak session

**From:** [TokenHandlerController.cs:32](../src/AppForeach.TokenHandler/Controllers/TokenHandlerController.cs) ("Revoke", "Logout", "User service").

**Now:** `Logout` removes the session from storage, deletes the cookie, calls `SignOutAsync("Cookies")` and `SignOutAsync("oidc")`, then returns `Redirect("/")`. The refresh token stays valid at Keycloak until it expires. The OIDC handler's sign-out looks for the `id_token` (for `id_token_hint`) among the auth cookie's saved tokens, not in the token cache, and the `Redirect("/")` after it probably overwrites the handler's redirect to Keycloak's end-session endpoint. Verify both against the sample.

**Do:**
- Move the logic into a service the endpoint calls.
- Read the session's tokens before removing it, and revoke the refresh token at `{Authority}/protocol/openid-connect/revoke` (RFC 7009) with the client credentials.
- Send the browser to Keycloak's end-session endpoint with `id_token_hint` and a configurable `post_logout_redirect_uri` (the `bff` client must allow that URI), and return that one redirect only.
- Consider making logout a POST so another site can't trigger it.

**Done when:** after logout Keycloak rejects the old refresh token and the SSO session is gone (signing in again asks for credentials); the service has tests.

## 7. Map the token handler endpoints in code

**From:** [TokenHandlerController.cs:34](../src/AppForeach.TokenHandler/Controllers/TokenHandlerController.cs) ("Configure endpoints programmatically", "User service + configure endpoints").

**Now:** `AddTokenHandler` calls `AddControllers().AddApplicationPart(...)`, which exposes `TokenHandlerController` (`/TokenHandler/authorize`, `/TokenHandler/logout`) and `RawTokenHandlerController` in every host, at fixed routes, and makes the host register MVC controllers.

**Do:**
- Add `MapTokenHandlerEndpoints(this IEndpointRouteBuilder ...)` (minimal APIs) with a configurable route prefix and paths, calling the services from tasks 5 and 6.
- Drop the application part registration, and decide whether `RawTokenHandlerController` stays, moves to the samples or goes.
- Update Poc.Yarp and the frontend's login/logout URLs if the paths change.

**Done when:** a host opts in with one `Map…` call, the paths come from options, and the library registers no controllers.

## 8. Run the refresh worker as a hosted service from the library

**From:** [BackgroundWorker/Program.cs:6](../src/AppForeach.TokenHandler.BackgroundWorker/Program.cs) ("Include as Hosted Service").

**Now:** `ExpiringTokensRefreshWorker` and `ExpiringTokensRefreshWorkerOptions` live in the `AppForeach.TokenHandler.BackgroundWorker` host project, so proactive refresh runs only if that separate process is deployed. A BFF can't choose to run it in-process.

**Do:**
- Move the worker and its options into the library (or a small hosting package) and add one extension, e.g. `AddExpiringTokensRefreshWorker(configure?)`, that registers the infrastructure, the options and the hosted service.
- Switch the BackgroundWorker's `Program.cs` to it; optionally let Poc.Yarp turn it on with a setting.
- Mind several BFF instances running it at once: each polls the same session index and refreshes the same sessions, and there is no distributed lock (see "Token storage" in AGENTS.md).

**Done when:** one call adds the worker to any host and the worker tests still pass.
