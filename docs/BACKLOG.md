# Backlog

## 1. Complete storage and refresh option configuration

**From:** [TokenHandlerOptions.cs:5](../src/AppForeach.TokenHandler/Extensions/TokenHandlerOptions.cs) (IdpOptions, RefreshToken Options, Caching Options, OIDC Options acr_values) and [ITokenStorageService.cs:9](../src/AppForeach.TokenHandler/Services/Token%20Storage/ITokenStorageService.cs) (Storage Options).

**Now:** `TokenHandlerOptions.OidcOptions` holds standard OIDC settings for both the BFF and refresh worker. `Authority`, client ID, and client secret are required and validated during BFF host startup. `TokenHandlerOptions` also holds the refresh window and required Redis connection. Storage still uses a hard-coded Redis `InstanceName`, and tokens are stored with `HybridCache.SetAsync` without explicit entry options, so their lifetime follows HybridCache's default.

**Do:**
- Consider grouping the remaining custom values into `Refresh` and `Storage` options as those areas grow.
- Make Redis `InstanceName` and token entry lifetime configurable if hosts need to override them.
- Send `acr_values` and similar parameters from the OIDC options (e.g. in `OnRedirectToIdentityProvider`).
- Set the token entry lifetime explicitly, tied to the session or refresh-token lifetime.
- `RefreshBeforeExpirationInMinutes` is a `TimeSpan`; consider renaming it, together with the worker's `ExpiringTokensRefreshWorker:RefreshBeforeExpirationInMinutes` key.
- Keep README, AGENTS.md and GLOSSARY.md aligned when configuration surfaces change.

**Done when:** infrastructure configuration is consistently registered, storage settings needed by hosts are configurable, and tests cover the supported options.

## 2. Session cookie settings

**From:** [TokenHandlerOptions.cs](../src/AppForeach.TokenHandler/Extensions/TokenHandlerOptions.cs) (cookie lifetime).

**Now:** Session cookie name and attributes are configurable through `TokenHandlerOptions`; defaults are `session-id`, HttpOnly, Secure, and SameSite=Lax. Issuance, lookup, and logout use the same configured name. The cookie has no explicit expiry (it is a browser-session cookie), and the server-side session has no lifetime of its own beyond the cache entry and refresh token.

**Do:**
- Decide the session lifetime model: sliding (extended on activity, e.g. by the middleware) or absolute (a hard cap, after which refresh stops). The cookie expiry and the cache entry lifetime from task 1 must agree with it.

**Done when:** session cookie lifetime is defined and coordinated with the cache entry lifetime.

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

**From:** the old `TokenHandlerController` ("Revoke", "Logout", "User service"); the logout handler is now `Logout` in [TokenHandlerEndpoints.cs](../src/AppForeach.TokenHandler/Endpoints/TokenHandlerEndpoints.cs).

**Now:** `Logout` (GET or POST `/TokenHandler/logout`) removes the request's session (Bearer header or cookie, both if they differ) from storage, deletes the cookie, calls `SignOutAsync("Cookies")` and `SignOutAsync("oidc")` and keeps the OIDC handler's redirect to Keycloak's end-session endpoint (Keycloak returns to `/signout-callback-oidc`, then `/`); if that sign-out throws it redirects to `/` with the local logout done. The refresh token stays valid at Keycloak until it expires. The OIDC handler takes the `id_token` for `id_token_hint` from the auth cookie's saved tokens, not from the token cache, so a session used without that cookie (Bearer header) logs out of Keycloak without a hint, and Keycloak asks for confirmation. The end-session redirect is covered by `TokenHandlerPipelineTests` against static metadata but hasn't been checked against the sample's Keycloak yet.

**Do:**
- Move the logic into a service the endpoint calls.
- Read the session's tokens before removing it, and revoke the refresh token at `{Authority}/protocol/openid-connect/revoke` (RFC 7009) with the client credentials.
- Take `id_token_hint` from the session's stored tokens, and make where the browser ends up after logout configurable (today `/` on the BFF, which YARP forwards to the API).
- Consider dropping GET from logout (`MapTokenHandlerEndpoints` maps it for GET and POST) so another site can't trigger it with a link; the frontend would then post to it.

**Done when:** after logout Keycloak rejects the old refresh token and the SSO session is gone (signing in again asks for credentials); the service has tests.

## 8. Run the refresh worker as a hosted service from the library

**From:** [BackgroundWorker/Program.cs:6](../src/AppForeach.TokenHandler.BackgroundWorker/Program.cs) ("Include as Hosted Service").

**Now:** `ExpiringTokensRefreshWorker` and `ExpiringTokensRefreshWorkerOptions` live in the `AppForeach.TokenHandler.BackgroundWorker` host project, so proactive refresh runs only if that separate process is deployed. A BFF can't choose to run it in-process.

**Do:**
- Move the worker and its options into the library (or a small hosting package) and add one extension, e.g. `AddExpiringTokensRefreshWorker(configure?)`, that registers the infrastructure, the options and the hosted service.
- Switch the BackgroundWorker's `Program.cs` to it; optionally let Poc.Yarp turn it on with a setting.
- Mind several BFF instances running it at once: each polls the same session index and refreshes the same sessions, and there is no distributed lock (see "Token storage" in AGENTS.md).

**Done when:** one call adds the worker to any host and the worker tests still pass.

## 9. Add logging across token handler flows

**Now:** Some failures are logged, such as logout failures at the identity provider, but logging is not consistent across the token handler. Important events and failures in authentication, token refresh, storage, and middleware flows can be difficult to diagnose.

**Do:**
- Review the token handler and worker flows and add structured logs at useful operational boundaries, especially for failures and skipped operations.
- Include relevant context such as the operation and failure reason while avoiding access tokens, refresh tokens, secrets, and other sensitive values.
- Keep expected conditions (for example, a missing session) at an appropriate log level and avoid noisy per-request success logs by default.

**Done when:** operators can identify why authentication, refresh, or storage operations failed from logs without exposing credentials or tokens.

## 10. Configure OIDC HTTPS metadata behavior

**From:** [Poc.Yarp/Program.cs](../samples/Poc.Yarp/Program.cs), which currently sets `options.OidcOptions.RequireHttpsMetadata = !builder.Environment.IsDevelopment()`.

**Now:** The sample derives `RequireHttpsMetadata` from the hosting environment, so hosts cannot set this behavior through configuration independently of the environment.

**Do:**
- Remove the environment-based assignment from the sample and make `RequireHttpsMetadata` configurable through application configuration, with an appropriate secure default.
- Run Keycloak over HTTPS in the sample setup as well, and update the related URLs, certificates/trust setup, and documentation so the sample exercises HTTPS metadata end to end.

**Done when:** the metadata HTTPS requirement is controlled by configuration and the sample can use Keycloak over HTTPS.

## 11. Configure token handler endpoint routes through `UseTokenHandler`

**From:** [Poc.Yarp/Program.cs](../samples/Poc.Yarp/Program.cs), which separately calls `app.MapTokenHandlerEndpoints(c => { c.AuthorizePath = "/authorize"; });`.

**Now:** Hosts configure the middleware with `app.UseTokenHandler()` and separately map token handler endpoints, splitting related setup across two calls.

**Do:**
- Move endpoint route configuration, including `AuthorizePath`, into the `UseTokenHandler` setup so the sample can configure the authorize path through `app.UseTokenHandler()`.
- Preserve endpoint mapping and middleware ordering requirements, and update endpoint pipeline tests and host documentation for the revised API.

**Done when:** a host configures the token handler endpoints and middleware through `UseTokenHandler`, with the sample's `/authorize` route retained.
