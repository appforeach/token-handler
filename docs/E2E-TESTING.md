# E2E and service integration tests

`tests/AppForeach.TokenHandler.Tests.e2e` tests the library through the sample frontend and Poc.Yarp using real Keycloak, Redis, Poc.Api and Poc.InternalApi. It also exercises the production Redis storage and locking services directly. It uses .NET 10, xUnit, Shouldly, and Playwright Chromium. Run the full E2E project against the standard sample stack.

## Prepare the environment

Run commands from the repository root. Install Docker with Compose, the .NET SDK, and PowerShell (`pwsh`; Windows PowerShell also works for the generated Playwright script).

Development and browser tests share `docker-compose.yml`. For the full suite, enable TimeMachine on Poc.Yarp. The refresh scenario uses the sample's five-minute refresh window and one-minute polling interval and advances virtual time to the relevant deadlines. Build and start the standard stack from the repository root so the frontend and library reflect the current source:

```powershell
$env:TimeMachine__Enabled = 'true'
docker compose up -d --build --wait --wait-timeout 180
docker compose ps
```

The realm is imported from `.keycloak/realms` when Postgres is fresh. Its seeded credentials are `test@example.com` / `test123` (username `test`). Browser tests share the development realm and Redis data, and use fresh browser contexts. Keep the seeded account available and avoid using it in concurrent manual sessions.

The role assertion requires the seeded user's `user` realm role and the BFF's `realm-roles-mapper` from `poc-realm.json`. For an existing realm imported before this mapper was added, use the Keycloak admin console under Clients > bff > Client scopes > bff-dedicated > Mappers. Add a User Realm Role mapper named `realm-roles-mapper` with claim name `roles`, multivalued String, and ID token inclusion enabled. Then retry with a fresh login.

The browser reaches `https://localhost:3000/`, then nginx forwards `/gateway` through `https://host.docker.internal:5198`. The standard Compose file uses bridge networking, host-published ports and the `host-gateway` mapping. Keycloak advertises `http://localhost:8080/realms/poc`; backchannels use service addresses. The login and logout callbacks remain `/gateway/signin-oidc` and `/gateway/signout-callback-oidc`. Browser contexts accept the repository's development TLS certificate.

Compose waits for infrastructure healthchecks. The browser fixture waits up to 60 seconds for the frontend, gateway, API, Internal API (`http://localhost:7200/InternalData`) and Keycloak discovery from the host, with three-second request timeouts and a target-specific error if a dependency is unavailable. A 401 is the expected readiness response for a protected route. Background refresh remains enabled. The refresh and missing-record scenarios also check the enabled TimeMachine endpoint, and the browser login helper reads the real Redis session index before logging in.

## Build and run

```powershell
dotnet restore tests/AppForeach.TokenHandler.Tests.e2e
dotnet build tests/AppForeach.TokenHandler.Tests.e2e -c Release --no-restore
pwsh tests/AppForeach.TokenHandler.Tests.e2e/bin/Release/net10.0/playwright.ps1 install chromium
dotnet test tests/AppForeach.TokenHandler.Tests.e2e -c Release --no-build
```

On Linux, use `install --with-deps chromium` when browser system dependencies are missing. On Windows without `pwsh`, the browser installation command is:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tests/AppForeach.TokenHandler.Tests.e2e/bin/Release/net10.0/playwright.ps1 install chromium
```

Use the generated installer after changing the Playwright package version so browser and driver match. See the [Playwright installation documentation](https://playwright.dev/dotnet/docs/intro).

Run a single independent scenario:

```powershell
dotnet test tests/AppForeach.TokenHandler.Tests.e2e -c Release --no-build --filter "FullyQualifiedName~Login_ReturnsToFrontendWithSession"
```

The E2E project contains 13 browser cases and 12 direct Redis service cases. Browser tests use fresh contexts and establish their own login preconditions through the UI. All cases run sequentially because same-user logout can affect identity-provider sessions, TimeMachine is shared by the sample BFF, and the restart scenario temporarily interrupts YARP. Each browser scenario removes its own identified session records in cleanup.

| Test | Contract |
| --- | --- |
| `Login_ReturnsToFrontendWithSession` | Login, session cookie attributes, profile access, persisted ticket, complete token response and session index, with tokens absent from browser storage. |
| `UserInfo_WithoutLogin_ReturnsUnauthorized` | Exact 401, no redirect, visible no-session message. |
| `UserInfo_WithLogin_ReturnsProfile` | 200, username/email and realm roles in JSON and displayed profile. |
| `BffApi_WithoutLogin_ReturnsUnauthorized` | Exact 401 and displayed failure. |
| `BffApi_WithLogin_ReturnsWeather` | 200, nonempty weather array with expected field types and displayed response. |
| `InternalApi_WithoutLogin_ReturnsUnauthorized` | Exact 401, no redirect and displayed failure from the Internal API control. |
| `InternalApi_WithLogin_ReturnsInternalData` | 200, nonempty internal data array with expected field types and displayed response. |
| `Logout_AfterLogin_RemovesAccessToBothEndpoints` | Logout, removal of browser cookie and Redis session records, and HTTP 401 even when the previous cookie is replayed. |
| `AccessToken_EnteringRefreshWindow_IsRefreshedByHostedWorker` | Virtual polling outside and inside the refresh window, updated token response under the original session ID, and protected API access. |
| `InvalidCookie_RejectsBothProtectedEndpoints` | Browser presents an invalid session cookie and both protected endpoints return HTTP 401. |
| `MissingSessionRecord_RejectsBothProtectedEndpoints` | Two cases remove either the authenticated session's Redis ticket or token response and verify both protected endpoints return HTTP 401. |
| `Session_SurvivesBrowserReloadAndBffRestart` | Browser reload and a restart of YARP preserve the original session and its access to userinfo and the protected API. |

The restart scenario runs `docker compose restart yarp` from the repository checkout and waits for service readiness. It briefly interrupts the BFF while Keycloak and Redis continue running. Execute this scenario on the dedicated local development stack. Select it with `--filter "FullyQualifiedName~Session_SurvivesBrowserReloadAndBffRestart"`.

Each interaction registers its HTTP response wait before clicking. UI results are polled within the configured timeout. The refresh scenario derives its virtual time from the actual access token expiration and verifies token replacement without logging token values. Userinfo is `/gateway/TokenHandler/userinfo`, the weather API route is `/gateway/weatherforecast`, and the Internal API chain uses `/gateway/InternalDataProxy`.

For anonymous access, no redirect means HTTP 401 with no request redirect chain and no browser navigation. Cookie authentication can still include a `Location` header on that 401; its presence alone is not a redirect.

The sample exposes these stable HTML IDs:

| ID | Element |
| --- | --- |
| `login-button` | Login control |
| `logout-button` | Logout control |
| `userinfo-button` | Profile request control |
| `bff-api-button` | Weather API request control |
| `internal-api-button` | Internal API request control |
| `userinfo-result` | Always-present profile result panel |
| `bff-api-result` | Always-present weather result panel |
| `internal-api-result` | Always-present Internal API result panel |

Tests use those IDs; Keycloak interaction uses its existing `username`, `password`, and `kc-login` IDs. Layout and button wording are not selectors.

## Configuration and diagnostics

The E2E project also has real Redis service integration tests under `Sessions`, marked with the `RedisIntegration` category. They use independent production service providers, test token and ticket storage, TTLs, session removal, and distributed locks, and connect to `localhost:6379` with logical database 1. They need only the Redis service and do not initialize Playwright. Each test tracks and removes its own sessions.

```powershell
docker compose up -d --wait redis
dotnet test tests/AppForeach.TokenHandler.Tests.e2e -c Release --filter "Category=RedisIntegration"
```

| Test class | Cases | Coverage |
| --- | ---: | --- |
| `TokenStorageTests` | 4 | Complete token round trip, cross-provider index and update, removal, JWT and response lifetime TTLs. |
| `TicketStorageTests` | 3 | Ticket storage and renewal, independent expiry, full session removal. |
| `SessionLockTests` | 5 | Session and index lock contention, cancellation and reacquisition, concurrent index mutations. |

| Environment variable | Default | Purpose |
| --- | --- | --- |
| `E2E_BASE_URL` | `https://localhost:3000/` | Frontend origin, with a trailing slash. |
| `E2E_AUTHORITY` | `http://localhost:8080/realms/poc/` | Realm URL, with a trailing slash. |
| `E2E_API_URL` | `http://localhost:5149/weatherforecast` | Direct protected API readiness URL. |
| `E2E_BFF_URL` | `https://localhost:5198/` | Direct BFF origin for TimeMachine control. |
| `E2E_READY_TIMEOUT_SECONDS` | `60` | Overall host readiness timeout, 1-600 seconds. |
| `E2E_TIMEOUT_SECONDS` | `15` | Browser action/navigation/response/result timeout, 1-600 seconds. |
| `E2E_HEADED` | unset | Set to `1` for a visible Chromium window. |
| `E2E_ARTIFACTS_DIR` | `TestResults/e2e` under the test output directory | Diagnostic root; use an absolute path for predictable placement. |

Alternate origins require matching issuer, frontend build URL, and callback registrations in the prepared environment; changing only `E2E_BASE_URL` does not reconfigure Compose.

Failed browser scenarios save a test-specific directory containing `failure.txt` (exception and current URL), `browser.log`, `trace.zip`, and `page.png` when the page is available. The test output reports the directory. Diagnostics errors are reported without replacing the original test exception. Setup readiness errors identify the unavailable dependency before launching the browser. Results are ignored by Git; traces may contain session/authentication material and should stay local by default.

```powershell
pwsh tests/AppForeach.TokenHandler.Tests.e2e/bin/Release/net10.0/playwright.ps1 show-trace <path-to-trace.zip>
docker compose logs --no-color
docker compose ps
```

For readiness failures, check service status, host-gateway reachability, and Keycloak startup logs. If a browser cannot locate the frontend IDs, rebuild and recreate the frontend with `docker compose up -d --build --force-recreate --no-deps frontend`.

## Teardown and ordinary tests

Keep the standard stack running for development or stop it while preserving its persistent data:

```powershell
docker compose stop
```

To run only the ordinary library tests without Docker or Playwright:

```powershell
dotnet test tests/AppForeach.TokenHandler.Tests -c Release
```

## Controlled-time refresh test

Run the refresh scenario individually against the enabled stack prepared above:

```powershell
dotnet test tests/AppForeach.TokenHandler.Tests.e2e -c Release --no-build --filter "FullyQualifiedName~AccessToken_EnteringRefreshWindow_IsRefreshedByHostedWorker"
```

The scenario freezes the BFF clock at its current UTC time, logs in, identifies the newly indexed session in Redis, and reads the access token expiration. It advances the clock to an early polling deadline and confirms the existing token is retained. It then advances into the proactive refresh window, waits for the actual hosted scheduler to persist a different access token, and verifies that the protected API responds with HTTP 200. The test restores system time in cleanup, including after a failed assertion. Keep this development stack free of concurrent manual sessions or other refresh workers during the controlled-time scenario.

The sample's `IDateTimeProvider` controls token-handler time comparisons and the scheduler's delays. Keycloak token issuance, Redis TTLs, framework authentication clocks, downstream JWT validation, and browser cookies continue to follow real time. Clock commands use the direct BFF origin and require `TimeMachine__Enabled=true`. The clock is shared by all sessions in that BFF. For manual investigation, use `GET /TimeMachine/time` to read `utcNow`, `isOverridden` and `nextDelayDueUtc`, `PUT /TimeMachine/time` with a JSON datetime including the UTC offset, and `DELETE /TimeMachine/time` to reset. The repository's development TLS certificate applies to the direct BFF origin as well.

To run the eight lifecycle scenarios on the default sample configuration, disable TimeMachine and recreate YARP:

```powershell
$env:TimeMachine__Enabled = 'false'
docker compose up -d --build --wait --wait-timeout 180
dotnet test tests/AppForeach.TokenHandler.Tests.e2e -c Release --no-build --filter "FullyQualifiedName~LifecycleTests"
```
