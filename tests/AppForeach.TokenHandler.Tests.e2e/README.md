# E2E tests

The E2E project contains 13 browser cases and 12 direct Redis service cases. The tests run against the repository's Docker Compose stack with the sample frontend, YARP BFF, Keycloak, Redis, protected API and Internal API. Direct storage and locking scenarios require only Redis.

## 1. Start the local stack

Install Docker with Compose and the .NET 10 SDK. Run the following commands from the repository root using PowerShell or Windows Command Prompt (`cmd.exe`). Commands without environment variable assignments work in both shells.

PowerShell

```powershell
$env:TimeMachine__Enabled = 'true'
docker compose up -d --build --wait --wait-timeout 180
docker compose ps
```

Command Prompt

```cmd
set "TimeMachine__Enabled=true"
docker compose up -d --build --wait --wait-timeout 180
docker compose ps
```

Enabling TimeMachine before starting Compose lets the refresh test advance the BFF clock and trigger the background worker immediately. The standard sample polling interval and refresh window apply.

The frontend is available at `https://localhost:3000/`. The seeded Keycloak credentials are `test@example.com` and `test123`.

The role assertion expects the `bff` client to include realm roles in the ID token's `roles` claim. If using a persisted realm created before the mapper was added, see the [realm setup instructions](../../docs/E2E-TESTING.md#prepare-the-environment).

To check that TimeMachine is enabled, query the BFF directly.

```powershell
curl.exe -k https://localhost:5198/TimeMachine/time
```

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

Run only the reload and restart scenario on the running repository Compose stack. It briefly interrupts YARP, waits for readiness, and uses the existing browser cookie to verify session persistence.

```cmd
dotnet test tests/AppForeach.TokenHandler.Tests.e2e -c Debug --filter "FullyQualifiedName~Session_SurvivesBrowserReloadAndBffRestart"
```

Run the authenticated and anonymous Internal API scenarios.

```cmd
dotnet test tests/AppForeach.TokenHandler.Tests.e2e -c Debug --filter "FullyQualifiedName~LifecycleTests.InternalApi_"
```

Run the direct Redis service integration tests with only Redis running. These tests use database 1 of the standard Compose Redis instance and remove their own test sessions during cleanup. Chromium and YARP are unnecessary for this filter.

```cmd
docker compose up -d --wait redis
dotnet test tests/AppForeach.TokenHandler.Tests.e2e -c Debug --filter "FullyQualifiedName~AppForeach.TokenHandler.Tests.e2e.Services."
```

## 4. Debug locally

Keep the Compose stack running. To watch Chromium during a test and allow additional time for debugging, set the following environment variables in the shell that launches the tests or your IDE.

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

After changing the token handler library, Poc.Yarp or Poc.TimeMachine, rebuild the BFF container before running the tests again.

PowerShell

```powershell
$env:TimeMachine__Enabled = 'true'
docker compose up -d --build --no-deps yarp
```

Command Prompt

```cmd
set "TimeMachine__Enabled=true"
docker compose up -d --build --no-deps yarp
```

Failed tests save browser traces, screenshots and logs under the test output directory's `TestResults/e2e` folder. View the BFF logs with `docker compose logs -f yarp`.

## 5. Finish debugging

The refresh test resets TimeMachine during cleanup. If you interrupt the debugger before cleanup, restore system time manually.

```powershell
curl.exe -k -X DELETE https://localhost:5198/TimeMachine/time
```

To return the running stack to its default clock configuration, recreate YARP with TimeMachine disabled.

PowerShell

```powershell
$env:TimeMachine__Enabled = 'false'
docker compose up -d --no-deps yarp
```

Command Prompt

```cmd
set "TimeMachine__Enabled=false"
docker compose up -d --no-deps yarp
```

Or stop the stack with `docker compose stop` to retain the development data.

For detailed test scenarios, configuration and troubleshooting, see [E2E testing documentation](../../docs/E2E-TESTING.md).
