# E2E tests

The E2E project contains 13 browser cases. The tests run against the repository's Docker Compose stack with the sample frontend, YARP BFF, Keycloak, Redis, protected API and Internal API. They verify Redis session, ticket and token persistence during login, authenticated requests, background refresh and logout.

## 1. Prepare the host

Install Docker with Compose and the .NET 10 SDK. Start Docker and leave the sample ports free (80, 3000, 5149, 5198, 6379, 7200 and 8080). Stop a running development stack with `docker compose stop` to preserve its data.

The shared xUnit fixture uses Testcontainers to build and start `docker-compose.yml` once per run, including filtered runs. Each run gets a unique project name and fresh Postgres and Redis volumes. Keycloak imports the seeded account `test@example.com` / `test123` and BFF role mapper. TimeMachine is enabled by default.

The fixture waits for service readiness and removes the project and its volumes after the run. The restart test requires the host Docker Compose CLI and targets the fixture's project by name.

## 2. Build and install Chromium

PowerShell (`pwsh`)

```powershell
dotnet build tests/AppForeach.TokenHandler.Tests.e2e -c Debug
pwsh tests/AppForeach.TokenHandler.Tests.e2e/bin/Debug/net10.0/playwright.ps1 install chromium
```

Command Prompt (using Windows PowerShell for the installer)

```cmd
dotnet build tests/AppForeach.TokenHandler.Tests.e2e -c Debug
powershell -NoProfile -ExecutionPolicy Bypass -File tests\AppForeach.TokenHandler.Tests.e2e\bin\Debug\net10.0\playwright.ps1 install chromium
```

Install Chromium on the first run and after updating the Playwright package.

## 3. Run tests

Run the entire E2E suite from either PowerShell or Command Prompt.

```powershell
dotnet test tests/AppForeach.TokenHandler.Tests.e2e -c Debug
```

Run only the background token refresh test.

```powershell
dotnet test tests/AppForeach.TokenHandler.Tests.e2e -c Debug --filter "FullyQualifiedName~AccessToken_EnteringRefreshWindow_IsRefreshedByHostedWorker"
```

Run the browser persistence checks, including invalid cookies, missing persisted session records and survival across a BFF restart.

```cmd
dotnet test tests/AppForeach.TokenHandler.Tests.e2e -c Debug --filter "FullyQualifiedName~SessionPersistenceTests"
```

The missing-record scenarios freeze the BFF clock so the background worker cannot remove the test session before the unauthorized requests are checked. They remove only their own ticket or token record and restore system time during cleanup.

Run only the reload and restart scenario in its own Compose project. It briefly interrupts YARP, waits for readiness, and uses the existing browser cookie to verify session persistence.

```cmd
dotnet test tests/AppForeach.TokenHandler.Tests.e2e -c Debug --filter "FullyQualifiedName~Session_SurvivesBrowserReloadAndBffRestart"
```

Run the authenticated and anonymous Internal API scenarios.

```cmd
dotnet test tests/AppForeach.TokenHandler.Tests.e2e -c Debug --filter "FullyQualifiedName~LifecycleTests.InternalApi_"
```

## 4. Debug locally

To watch Chromium during a test and allow additional time for debugging, set the following environment variables in the shell that launches the tests or your IDE.

PowerShell

```powershell
$env:E2E_HEADED = '1'
$env:E2E_TIMEOUT_SECONDS = '300'
```

Command Prompt

```cmd
set "E2E_HEADED=1"
set "E2E_TIMEOUT_SECONDS=300"
```

Open `AppForeach.TokenHandler.slnx` in your IDE, set breakpoints in the E2E project and debug the selected test from Test Explorer or the IDE's test runner. The browser and tests run locally while the sample services run in Docker.

Each run rebuilds the sample services. Failed tests save browser traces, screenshots and logs under the test output directory’s `TestResults/e2e` folder.

For detailed test scenarios, configuration and troubleshooting, see [E2E testing documentation](../../docs/E2E-TESTING.md).
