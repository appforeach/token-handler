# token-handler-e2e Specification

## Purpose

Provide a repeatable browser acceptance harness that validates the token handler library's session lifecycle against a real identity provider, shared storage, and a protected downstream API.

## Requirements

### Requirement: Dedicated environment runs the library through real services

The E2E environment MUST run the sample frontend, BFF, protected API, identity provider, and shared storage using the repository library build. It MUST retain the existing host-published port and host-gateway approach, keep background refresh enabled, and isolate its persistent data from the development stack.

#### Scenario: Start a fresh E2E environment

- **GIVEN** the development stack is stopped and the documented host ports are available
- **WHEN** the developer starts the dedicated E2E Compose configuration
- **THEN** the browser can reach the frontend at `https://localhost:3000/` and authenticate against the imported test realm
- **AND** the BFF uses real shared storage and has background refresh enabled
- **AND** E2E data is stored independently of development volumes

### Requirement: Environment lifecycle is explicit and bounded

The harness MUST document manual development-stack shutdown, E2E startup, browser setup, execution, diagnostics, and E2E-only teardown. It MUST wait for required services within a bounded timeout before scenarios execute and report an actionable failure when readiness cannot be established.

#### Scenario: A required service is unavailable

- **GIVEN** a required service cannot become ready
- **WHEN** the developer runs the readiness check or browser suite
- **THEN** execution fails within the documented timeout and identifies the unavailable dependency

#### Scenario: Remove E2E data

- **WHEN** the developer follows the documented E2E teardown and reset commands
- **THEN** only resources belonging to the E2E Compose project are removed
- **AND** development persistent data is retained

### Requirement: Browser login completes the identity-provider round trip

The suite MUST verify login by clicking the frontend login control, entering the seeded user's credentials on the identity-provider page, and waiting for the browser to return to the frontend. It MUST confirm that the resulting session permits a protected request.

#### Scenario: Login with the seeded user

- **GIVEN** a fresh browser context with no authenticated session
- **WHEN** the user clicks Login and submits `test@example.com` and `test123` on the identity-provider page
- **THEN** the browser returns to `https://localhost:3000/`
- **AND** a subsequent userinfo request succeeds with the seeded user's identity
- **AND** the browser holds a secure HttpOnly session cookie

### Requirement: Userinfo scenarios cover authenticated and anonymous access

The suite MUST independently verify userinfo through the frontend control with and without a browser login. It MUST check the HTTP response and visible result, including the authenticated user's username and email and rejection without an identity-provider redirect for anonymous access.

#### Scenario: Authenticated userinfo

- **GIVEN** a browser context that completed login
- **WHEN** the user clicks Get User Info
- **THEN** `/gateway/TokenHandler/userinfo` returns HTTP 200 with username `test` and email `test@example.com`
- **AND** the frontend displays that profile

#### Scenario: Anonymous userinfo

- **GIVEN** a fresh browser context without login
- **WHEN** the user clicks Get User Info
- **THEN** `/gateway/TokenHandler/userinfo` returns HTTP 401 without a login redirect
- **AND** the frontend displays the no-active-session result and remains on the frontend

### Requirement: Proxied API scenarios cover authenticated and anonymous access

The suite MUST independently verify the BFF API control with and without a browser login. Authenticated requests MUST reach the protected downstream API using the library's session handling; anonymous requests MUST return HTTP 401. The suite MUST assert response status and meaningful JSON structure without depending on random weather values.

#### Scenario: Authenticated BFF API request

- **GIVEN** a browser context that completed login
- **WHEN** the user clicks BFF API
- **THEN** `/gateway/weatherforecast` returns HTTP 200 with a nonempty weather JSON array
- **AND** the frontend displays the returned data

#### Scenario: Anonymous BFF API request

- **GIVEN** a fresh browser context without login
- **WHEN** the user clicks BFF API
- **THEN** `/gateway/weatherforecast` returns HTTP 401
- **AND** the frontend displays an API failure result and remains on the frontend

### Requirement: Logout ends browser access to the session

The suite MUST verify a browser login followed by logout through the frontend's POST-based logout control. It MUST check the return to the frontend, removal of the local session cookie, and rejection of both userinfo and proxied API access in that same browser context.

#### Scenario: Login and logout

- **GIVEN** a browser context that completed login and can access a protected endpoint
- **WHEN** the user clicks Logout and the sign-out navigation finishes
- **THEN** the browser returns to `https://localhost:3000/` without the session cookie
- **AND** subsequent userinfo and BFF API control clicks both produce HTTP 401

### Requirement: Relevant controls have stable identifiers

The frontend MUST expose unique HTML IDs for Login, Logout, Get User Info, BFF API, and the userinfo and API result panels. Browser scenarios MUST locate these controls by those identifiers so visual wording and layout changes do not break interaction.

#### Scenario: Locate controls and results

- **WHEN** the frontend is loaded before or after a login round trip
- **THEN** each supported control and result panel has its documented unique HTML ID
- **AND** result panel identifiers remain available when a result is empty

### Requirement: Scenarios are isolated and failures are diagnosable

The six acceptance tests MUST run independently using a fresh browser context per test, without shared authenticated browser state or test-order dependencies. Execution MUST use bounded navigation and response waits. Failures MUST retain browser diagnostics, and the documented procedure MUST allow collection of service logs.

#### Scenario: Run one acceptance test

- **WHEN** a developer selects any one of the six tests
- **THEN** it establishes its own authentication preconditions and runs without earlier tests

#### Scenario: A browser scenario fails

- **WHEN** an action, navigation, response, or assertion fails
- **THEN** the test terminates within its configured bounds and saves browser diagnostics associated with that test

### Requirement: Browser acceptance execution is explicitly selected

The E2E project MUST provide a documented command for explicit execution. The ordinary solution test command MUST continue to run without requiring an E2E stack or installed browser.

#### Scenario: Run ordinary tests without E2E dependencies

- **GIVEN** the E2E stack is stopped and browser binaries are unavailable
- **WHEN** a developer runs the existing ordinary solution test command
- **THEN** browser acceptance tests are not executed and do not cause dependency failures
