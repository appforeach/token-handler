# Browser acceptance tests

`tests/AppForeach.TokenHandler.Tests.e2e` tests the library through the sample frontend and Poc.Yarp using real Keycloak, Redis, and Poc.Api. It uses .NET 10, xUnit, Shouldly, and Playwright Chromium. The project is run explicitly and is not included in the ordinary solution test command or CI job.

## Prepare the environment

Run commands from the repository root. Install Docker with Compose, the .NET SDK, and PowerShell (`pwsh`; Windows PowerShell also works for the generated Playwright script).

The E2E stack deliberately reuses development host ports: 80, 3000, 5149, 5198, 6379, and 8080. Stop the standard stack and any locally running services using those ports first. This stops containers without deleting development volumes:

```powershell
docker compose -p token-handler -f docker-compose.yml stop
```

If the development stack was started under another project name, substitute that name above. Do not combine the two Compose files. There is no automatic shutdown/startup script.

The dedicated project owns separate `token-handler-e2e_postgres_data`, `token-handler-e2e_redis_data`, and `token-handler-e2e_poc-network` resources. For a clean fixture, remove only previous E2E data, then build and start:

```powershell
docker compose -p token-handler-e2e -f docker-compose.e2e.yml down -v
docker compose -p token-handler-e2e -f docker-compose.e2e.yml up -d --build --wait --wait-timeout 180
docker compose -p token-handler-e2e -f docker-compose.e2e.yml ps
```

Infrastructure image digests pin the tested PostgreSQL 16.16, Redis 7.4.12, and Keycloak 26.8.2 images. Application images build from repository sources. The realm is imported from `.keycloak/realms` when Postgres is fresh. Its seeded credentials are `test@example.com` / `test123` (username `test`). Test client secrets and development TLS certificates are for this local harness.

The browser reaches `https://localhost:3000/`, then nginx forwards `/gateway` through `https://host.docker.internal:5198`. The E2E Compose file retains the standard bridge network and host-published ports and adds the Linux `host-gateway` mapping. Keycloak advertises `http://localhost:8080/realms/poc`; backchannels use service addresses. The login and logout callbacks remain `/gateway/signin-oidc` and `/gateway/signout-callback-oidc`. Browser contexts accept the repository's development TLS certificate.

The `readiness` container probes frontend, gateway, API, and discovery while infrastructure uses its existing healthchecks. `--wait-timeout 180` bounds startup readiness after builds. The browser fixture separately waits up to 60 seconds, checking the same required paths from the host, with three-second request timeouts and a target-specific error if a dependency is unavailable. A 401 is the expected readiness response for a protected route; successful authentication is checked by the tests. Background refresh remains enabled.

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
docker compose -p token-handler-e2e -f docker-compose.e2e.yml logs --no-color
docker inspect token-handler-e2e-readiness-1 --format '{{json .State.Health}}'
```

Collect logs before teardown. For readiness failures, check the last healthcheck output, shared-port conflicts, host-gateway reachability, and Keycloak import/startup logs.

## Teardown and ordinary tests

Only the E2E project and its data are removed by this command:

```powershell
docker compose -p token-handler-e2e -f docker-compose.e2e.yml down -v
dotnet build AppForeach.TokenHandler.slnx -c Release
dotnet test AppForeach.TokenHandler.slnx -c Release --no-build
```

The ordinary commands require neither the E2E stack nor Playwright browsers. Restore the previously stopped development containers when needed:

```powershell
docker compose -p token-handler -f docker-compose.yml start
```

## Future controlled-time tests

The library is the test target; the samples provide its running host. This phase covers browser-visible session behavior. It makes no acceptance claim about roles, internal API chaining, client credentials, server-side revocation internals, token expiration, or refresh timing.

A later Compose overlay can add a time-machine service. An explicit feature toggle in Poc.Yarp can register an `IDateTimeProvider` adapter before the library's `TryAddSingleton` registrations. Keep the external controller and test configuration in the host, using the existing library clock contract. No toggle, adapter, or time-machine service is implemented in this phase.

That future change must also replace the refresh scheduler's real `Task.Delay` with a suitable controllable mechanism. Advancing `IDateTimeProvider` alone does not advance polling, Redis TTLs, Keycloak token issuance, framework authentication clocks, or browser cookie expiry. Define the clock boundaries with the future refresh scenarios; the initial suite runs with real time and background refresh enabled.
