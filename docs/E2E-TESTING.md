# Browser acceptance tests

`tests/AppForeach.TokenHandler.Tests.e2e` tests the library through the sample frontend and Poc.Yarp using real Keycloak, Redis, and Poc.Api. It uses .NET 10, xUnit, Shouldly, and Playwright Chromium. Run the E2E project against the standard sample stack.

## Prepare the environment

Run commands from the repository root. Install Docker with Compose, the .NET SDK, and PowerShell (`pwsh`; Windows PowerShell also works for the generated Playwright script).

Development and browser tests share `docker-compose.yml`. Build and start the standard stack from the repository root so the frontend and library reflect the current source:

```powershell
docker compose up -d --build --wait --wait-timeout 180
docker compose ps
```

The realm is imported from `.keycloak/realms` when Postgres is fresh. Its seeded credentials are `test@example.com` / `test123` (username `test`). Browser tests share the development realm and Redis data, and use fresh browser contexts. Keep the seeded account available and avoid using it in concurrent manual sessions.

The browser reaches `https://localhost:3000/`, then nginx forwards `/gateway` through `https://host.docker.internal:5198`. The standard Compose file uses bridge networking, host-published ports and the `host-gateway` mapping. Keycloak advertises `http://localhost:8080/realms/poc`; backchannels use service addresses. The login and logout callbacks remain `/gateway/signin-oidc` and `/gateway/signout-callback-oidc`. Browser contexts accept the repository's development TLS certificate.

Compose waits for infrastructure healthchecks. The browser fixture waits up to 60 seconds for the frontend, gateway, API and Keycloak discovery from the host, with three-second request timeouts and a target-specific error if a dependency is unavailable. A 401 is the expected readiness response for a protected route; successful authentication is checked by the tests. Background refresh remains enabled.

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

All six tests use a fresh browser context and establish their own login preconditions through the UI. They run sequentially because same-user logout can affect identity-provider sessions. The browser process is shared and disposed with the fixture; no authenticated browser state is shared.

| Test | Contract |
| --- | --- |
| `Login_ReturnsToFrontendWithSession` | Login button, Keycloak credentials, redirect back, secure HttpOnly cookie, profile access. |
| `UserInfo_WithoutLogin_ReturnsUnauthorized` | Exact 401, no redirect, visible no-session message. |
| `UserInfo_WithLogin_ReturnsProfile` | 200, username/email JSON and displayed profile. |
| `BffApi_WithoutLogin_ReturnsUnauthorized` | Exact 401 and displayed failure. |
| `BffApi_WithLogin_ReturnsWeather` | 200, nonempty weather array with expected field types and displayed response. |
| `Logout_AfterLogin_RemovesAccessToBothEndpoints` | Login, logout POST, redirect back, cookie removal, then both protected endpoints return 401. |

Each interaction registers its HTTP response wait before clicking. UI results are polled within the configured timeout; tests do not depend on random weather values, token bytes, or wall-clock dates. Userinfo is `/gateway/TokenHandler/userinfo` and the API route is `/gateway/weatherforecast`.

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

## Future controlled-time tests

The library is the test target; the samples provide its running host. This phase covers browser-visible session behavior. It makes no acceptance claim about roles, internal API chaining, client credentials, server-side revocation internals, token expiration, or refresh timing.

A future time-machine implementation can be integrated into Poc.Yarp on the standard stack. An environment variable can select an `IDateTimeProvider` adapter before the library's `TryAddSingleton` registrations. Normal operation uses current UTC time, and controlled-time scenarios can use a preset time. The clock adapter and configuration will be implemented with the future refresh tests.

That future change must also replace the refresh scheduler's real `Task.Delay` with a suitable controllable mechanism. Advancing `IDateTimeProvider` alone does not advance polling, Redis TTLs, Keycloak token issuance, framework authentication clocks, or browser cookie expiry. Define the clock boundaries with the future refresh scenarios; the initial suite runs with real time and background refresh enabled.
