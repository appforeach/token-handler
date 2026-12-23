# Browser acceptance tests

`tests/AppForeach.TokenHandler.Tests.e2e` tests the library through the sample frontend and Poc.Yarp using real Keycloak, Redis, and Poc.Api. It uses .NET 10, xUnit, Shouldly, and Playwright Chromium. Run the E2E project against the standard sample stack.

## Prepare the environment

Run commands from the repository root. Install Docker with Compose, the .NET SDK, and PowerShell (`pwsh`; Windows PowerShell also works for the generated Playwright script).

Development and browser tests share `docker-compose.yml`. For the full suite, enable TimeMachine on Poc.Yarp and configure a one-minute refresh window with a ten-second polling interval. Build and start the standard stack from the repository root so the frontend and library reflect the current source:

```powershell
$env:TimeMachine__Enabled = 'true'
$env:TokenHandler__AccessTokenOptions__RefreshBeforeExpirationInMinutes = '00:01:00'
$env:ExpiringTokensRefreshWorker__PollingIntervalInMinutes = '00:00:10'
docker compose up -d --build --wait --wait-timeout 180
docker compose ps
```

The realm is imported from `.keycloak/realms` when Postgres is fresh. Its seeded credentials are `test@example.com` / `test123` (username `test`). Browser tests share the development realm and Redis data, and use fresh browser contexts. Keep the seeded account available and avoid using it in concurrent manual sessions.

The browser reaches `https://localhost:3000/`, then nginx forwards `/gateway` through `https://host.docker.internal:5198`. The standard Compose file uses bridge networking, host-published ports and the `host-gateway` mapping. Keycloak advertises `http://localhost:8080/realms/poc`; backchannels use service addresses. The login and logout callbacks remain `/gateway/signin-oidc` and `/gateway/signout-callback-oidc`. Browser contexts accept the repository's development TLS certificate.

Compose waits for infrastructure healthchecks. The browser fixture waits up to 60 seconds for the frontend, gateway, API and Keycloak discovery from the host, with three-second request timeouts and a target-specific error if a dependency is unavailable. A 401 is the expected readiness response for a protected route; successful authentication is checked by the tests. Background refresh remains enabled. The refresh scenario also checks the enabled TimeMachine endpoint and reads the real Redis session index before logging in.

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

All seven tests use a fresh browser context and establish their own login preconditions through the UI. They run sequentially because same-user logout can affect identity-provider sessions and the TimeMachine clock is shared by the sample BFF. The browser process is shared and disposed with the fixture; no authenticated browser state is shared.

| Test | Contract |
| --- | --- |
| `Login_ReturnsToFrontendWithSession` | Login button, Keycloak credentials, redirect back, secure HttpOnly cookie, profile access. |
| `UserInfo_WithoutLogin_ReturnsUnauthorized` | Exact 401, no redirect, visible no-session message. |
| `UserInfo_WithLogin_ReturnsProfile` | 200, username/email JSON and displayed profile. |
| `BffApi_WithoutLogin_ReturnsUnauthorized` | Exact 401 and displayed failure. |
| `BffApi_WithLogin_ReturnsWeather` | 200, nonempty weather array with expected field types and displayed response. |
| `Logout_AfterLogin_RemovesAccessToBothEndpoints` | Login, logout POST, redirect back, cookie removal, then both protected endpoints return 401. |
| `AccessToken_EnteringRefreshWindow_IsRefreshedByHostedWorker` | Login, virtual polling outside and inside the refresh window, token replacement in Redis for the original session, and successful protected API access. |

Each interaction registers its HTTP response wait before clicking. UI results are polled within the configured timeout. The refresh scenario derives its virtual time from the actual access token expiration and verifies token replacement without logging token values. Userinfo is `/gateway/TokenHandler/userinfo` and the API route is `/gateway/weatherforecast`.

For anonymous access, no redirect means HTTP 401 with no request redirect chain and no browser navigation. Cookie authentication can still include a `Location` header on that 401; its presence alone is not a redirect.

The sample exposes these stable HTML IDs:

| ID | Element |
| --- | --- |
| `login-button` | Login control |
| `logout-button` | Logout control |
| `userinfo-button` | Profile request control |
| `bff-api-button` | Weather API request control |
| `userinfo-result` | Always-present profile result panel |
| `bff-api-result` | Always-present weather result panel |

Tests use those IDs; Keycloak interaction uses its existing `username`, `password`, and `kc-login` IDs. Layout and button wording are not selectors.

## Configuration and diagnostics

| Environment variable | Default | Purpose |
| --- | --- | --- |
| `E2E_BASE_URL` | `https://localhost:3000/` | Frontend origin, with a trailing slash. |
| `E2E_AUTHORITY` | `http://localhost:8080/realms/poc/` | Realm URL, with a trailing slash. |
| `E2E_API_URL` | `http://localhost:5149/weatherforecast` | Direct protected API readiness URL. |
| `E2E_BFF_URL` | `https://localhost:5198/` | Direct BFF origin for TimeMachine control. |
| `TokenHandler__AccessTokenOptions__RefreshBeforeExpirationInMinutes` | `00:01:00` for the refresh test | Refresh window used by the scenario. Match the value configured on Poc.Yarp. |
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

To run only the original six lifecycle scenarios on the default sample configuration, restore the standard polling settings and recreate YARP:

```powershell
$env:TimeMachine__Enabled = 'false'
$env:TokenHandler__AccessTokenOptions__RefreshBeforeExpirationInMinutes = '00:05:00'
$env:ExpiringTokensRefreshWorker__PollingIntervalInMinutes = '00:01:00'
docker compose up -d --build --wait --wait-timeout 180
dotnet test tests/AppForeach.TokenHandler.Tests.e2e -c Release --no-build --filter "FullyQualifiedName~LifecycleTests"
```
