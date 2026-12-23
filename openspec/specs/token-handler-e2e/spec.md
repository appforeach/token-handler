# token-handler-e2e Specification

## Purpose

Provide a repeatable browser acceptance harness that validates the token handler library's session lifecycle against a real identity provider, shared storage, and a protected downstream API.

## Requirements

### Requirement: The standard environment runs the library through real services

The E2E suite MUST use the standard `docker-compose.yml` development stack with the sample frontend, BFF, protected API, identity provider, and shared storage using the repository library build. It MUST retain host-published ports, host-gateway routing and enabled background refresh.

#### Scenario: Start the shared development environment

- **GIVEN** the documented host ports are available or the standard stack is running
- **WHEN** the developer builds and starts the standard Compose configuration
- **THEN** the browser can reach the frontend at `https://localhost:3000/` and authenticate against the imported test realm
- **AND** the BFF uses real shared storage and has background refresh enabled
- **AND** the tests use the shared development realm and storage with fresh browser contexts

### Requirement: Environment lifecycle is explicit and bounded

The harness MUST document standard stack startup, browser setup, execution, diagnostics, and optional shutdown preserving development data. It MUST wait for required services within a bounded timeout before scenarios execute and report an actionable failure when readiness cannot be established.

#### Scenario: A required service is unavailable

- **GIVEN** a required service cannot become ready
- **WHEN** the developer runs the readiness check or browser suite
- **THEN** execution fails within the documented timeout and identifies the unavailable dependency

#### Scenario: Stop the shared environment

- **WHEN** the developer follows the documented stack shutdown command
- **THEN** the standard services stop and development persistent data is retained

### Requirement: Browser login completes the identity-provider round trip

The suite MUST verify login by clicking the frontend login control, entering the seeded user's credentials on the identity-provider page, and waiting for the browser to return to the frontend. It MUST confirm that the resulting session permits a protected request and creates the corresponding ticket and complete token response in Redis.

#### Scenario: Login with the seeded user

- **GIVEN** a fresh browser context with no authenticated session
- **WHEN** the user clicks Login and submits `test@example.com` and `test123` on the identity-provider page
- **THEN** the browser returns to `https://localhost:3000/`
- **AND** a subsequent userinfo request succeeds with the seeded user's identity
- **AND** the browser holds a secure HttpOnly session cookie with SameSite=Lax
- **AND** the new session index entry, protected authentication ticket and stored access, refresh and ID tokens share the same session ID in Redis
- **AND** the token values are absent from browser cookies and browser-readable storage

### Requirement: Userinfo scenarios cover authenticated and anonymous access

The suite MUST independently verify userinfo through the frontend control with and without a browser login. It MUST check the HTTP response and visible result, including the authenticated user's username, email and roles and rejection without an identity-provider redirect for anonymous access.

#### Scenario: Authenticated userinfo

- **GIVEN** a browser context that completed login
- **WHEN** the user clicks Get User Info
- **THEN** `/gateway/TokenHandler/userinfo` returns HTTP 200 with username `test` and email `test@example.com`
- **AND** the roles include `user` and exclude `admin`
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

The suite MUST verify a browser login followed by logout through the frontend's POST-based logout control. It MUST check the return to the frontend, removal of the local session cookie, rejection of both userinfo and proxied API access in that same browser context, deletion of the session records from Redis, and rejection of the previously valid cookie after logout.

#### Scenario: Login and logout

- **GIVEN** a browser context that completed login and can access a protected endpoint
- **WHEN** the user clicks Logout and the sign-out navigation finishes
- **THEN** the browser returns to `https://localhost:3000/` without the session cookie
- **AND** subsequent userinfo and BFF API control clicks both produce HTTP 401
- **AND** the original session's token response, ticket and session index entry are absent from Redis

#### Scenario: Previously valid cookie is replayed after logout
- **GIVEN** the test retained its own session cookie before successful logout
- **WHEN** the browser presents that previously valid cookie again
- **THEN** userinfo and the protected API both return HTTP 401

### Requirement: Relevant controls have stable identifiers

The frontend MUST expose unique HTML IDs for Login, Logout, Get User Info, BFF API, Internal API, and the userinfo and both API result panels. Browser scenarios MUST locate these controls by those identifiers so visual wording and layout changes do not break interaction.

#### Scenario: Locate controls and results

- **WHEN** the frontend is loaded before or after a login round trip
- **THEN** each supported control and result panel has its documented unique HTML ID
- **AND** result panel identifiers remain available when a result is empty

### Requirement: Scenarios are isolated and failures are diagnosable

Acceptance tests MUST run independently using a fresh browser context per test, without shared authenticated browser state or test-order dependencies. Execution MUST use bounded navigation and response waits. Controlled-time scenarios MUST run sequentially with the other scenarios and restore system time after execution. Failures MUST retain browser diagnostics, and the documented procedure MUST allow collection of service logs.

#### Scenario: Run one acceptance test

- **WHEN** a developer selects any acceptance test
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

### Requirement: Controlled-time E2E exercises proactive token refresh

The E2E suite MUST exercise the running hosted refresh scheduler using the TimeMachine REST API and real Keycloak and Redis in the standard Compose stack. It MUST establish a fresh browser session, use its actual token expiration to advance time through the configured refresh window, and verify the persisted token response is updated for that same session while authenticated API access continues.

#### Scenario: An access token outside the proactive refresh window
- **GIVEN** a freshly logged-in browser session whose access token is outside the configured refresh window
- **AND** the TimeMachine clock is fixed and the hosted scheduler is waiting
- **WHEN** time is advanced to a scheduled poll that remains outside the refresh window and that cycle completes
- **THEN** the session's stored access token is unchanged

#### Scenario: An access token enters the proactive refresh window
- **GIVEN** the same logged-in session and its original access token
- **WHEN** the clock is advanced to a scheduled poll within the refresh window and the hosted scheduler completes the cycle
- **THEN** a fresh access token issued by Keycloak is persisted under the original session ID within a bounded wait
- **AND** the persisted token response still contains the refresh and ID tokens needed for the session
- **AND** the original session index entry and protected ticket remain available under that ID
- **AND** the logged-in browser can still access the protected downstream API with HTTP 200
- **AND** the refresh is observed before making the subsequent protected request

### Requirement: Controlled-time execution has explicit clock boundaries and cleanup

The E2E harness MUST document enabling TimeMachine and use the sample's standard refresh window and polling interval. The test MUST keep Keycloak, Redis expiration and framework authentication on their actual clocks, identify its own session, and reset the virtual clock after each controlled-time scenario, including failure paths.

#### Scenario: Run the refresh scenario on a configured stack
- **WHEN** a developer runs the refresh scenario on the documented standard Compose configuration
- **THEN** the scenario waits for TimeMachine readiness using a bounded timeout
- **AND** virtual time advances allow a poll both outside and inside the initial token's refresh window using the sample's standard timing settings
- **AND** it advances time through the REST API without waiting for the real token lifetime or polling interval to elapse

#### Scenario: TimeMachine is unavailable
- **WHEN** the controlled-time scenario runs without a reachable enabled clock endpoint
- **THEN** it reports an actionable configuration or readiness failure within the configured timeout

#### Scenario: Refresh verification fails
- **WHEN** an assertion, clock operation or refresh verification fails
- **THEN** the scenario attempts to restore system time in cleanup and reports any cleanup failure
- **AND** it retains the normal E2E diagnostics without recording raw access or refresh token values

### Requirement: Browser sessions survive reload and BFF restart

The E2E suite MUST verify that a browser retains its authenticated session after reloading the frontend and restarting the BFF while Redis and Keycloak remain running. It MUST correlate the browser session with the same persisted session ID and confirm that protected userinfo and API calls still succeed without another login.

#### Scenario: Reload an authenticated page
- **GIVEN** a browser has completed login and its ticket and token response are stored in Redis
- **WHEN** the browser reloads the frontend
- **THEN** userinfo and the protected API return HTTP 200 without a new login
- **AND** the original session ID still identifies the stored ticket and token response

#### Scenario: Restart the BFF with a live session
- **GIVEN** a browser has a valid session cookie and a known persisted session ID
- **WHEN** only the BFF is restarted and becomes ready within the configured timeout
- **THEN** the browser can present its existing cookie and obtain HTTP 200 from userinfo and the protected API without another login
- **AND** the original token and ticket session remain available in Redis

### Requirement: Browser access depends on valid persisted session data

The E2E suite MUST verify rejection when a browser supplies an invalid session cookie or presents a valid cookie whose ticket or token response is missing from Redis. Each missing-record scenario MUST establish its own login and remove only the relevant record belonging to that test session.

#### Scenario: Invalid session cookie
- **GIVEN** a fresh browser context containing an invalid session cookie
- **WHEN** it requests userinfo and the protected API
- **THEN** both return HTTP 401 without redirecting the browser to the identity provider

#### Scenario: Missing authentication ticket
- **GIVEN** a logged-in browser with a persisted ticket and token response
- **WHEN** the test removes that session's ticket from Redis and requests userinfo and the protected API with its existing cookie
- **THEN** both requests return HTTP 401

#### Scenario: Missing token response
- **GIVEN** a logged-in browser with a persisted ticket and token response
- **WHEN** the test removes that session's token response from Redis and requests userinfo and the protected API with its existing cookie
- **THEN** both requests return HTTP 401

### Requirement: Browser acceptance covers the protected Internal API chain

The E2E suite MUST verify the frontend's BFF-to-API-to-Internal API control using the real downstream services for authenticated and anonymous browser requests. Successful responses MUST contain meaningful internal-data JSON and be displayed by the frontend.

#### Scenario: Authenticated Internal API access
- **GIVEN** a browser has completed login through the frontend
- **WHEN** the user invokes the Internal API control
- **THEN** `/gateway/InternalDataProxy` returns HTTP 200 with a nonempty array of internal data items containing IDs, names, creation timestamps and active flags
- **AND** the frontend displays the returned data

#### Scenario: Anonymous Internal API access
- **GIVEN** a fresh browser context without login
- **WHEN** the user invokes the Internal API control
- **THEN** `/gateway/InternalDataProxy` returns HTTP 401 without a login redirect
- **AND** the frontend displays an API failure result

### Requirement: Token storage is verified against real Redis

Service-level integration tests in the E2E project MUST exercise the production token storage registration against the standard Compose Redis service. They MUST verify token parameter persistence, session indexing, visibility across independent service providers, replacement and removal, and retention derived from access-token expiration or response lifetime.

#### Scenario: Create and retrieve a token session across providers
- **WHEN** one service provider stores a complete token response using the initial-session operation
- **THEN** it returns a session ID and indexes that ID in Redis
- **AND** a separately initialized provider retrieves the same access, refresh and ID token values and response parameters

#### Scenario: Update the original session
- **GIVEN** two providers have read a stored token session
- **WHEN** one stores an updated response under the original ID
- **THEN** the other reads the updated token response under that ID and the index contains one entry for it

#### Scenario: Retain the token response for refresh retries
- **WHEN** a provider stores a JWT access token with a known future expiration or a response with a positive lifetime and no readable JWT expiration
- **THEN** the actual Redis entry lifetime matches the applicable remaining token lifetime plus the five-minute retry window within a bounded tolerance
- **AND** a subsequent longer-lived token response updates the Redis entry lifetime

#### Scenario: Token response without a usable lifetime
- **WHEN** a provider stores a response without a readable JWT expiration or a positive response lifetime
- **THEN** the actual Redis entry lifetime matches the five-minute fallback within a bounded tolerance

#### Scenario: Remove a token session
- **WHEN** a provider removes its indexed token session
- **THEN** another provider can no longer retrieve that token response or enumerate its session ID

### Requirement: Ticket storage and coordinated removal are verified against real Redis

Service-level integration tests MUST use the production ticket storage and session removal registrations against real Redis to verify byte persistence, independent expiry, renewal under the same ID and removal of the full token session.

#### Scenario: Ticket round trip and renewal across providers
- **WHEN** one provider stores ticket bytes with an expiration and then renews them under the same session ID
- **THEN** another provider can read the original and subsequently renewed bytes at that key
- **AND** the Redis lifetime reflects the renewed ticket expiration

#### Scenario: A ticket expires independently of its token response
- **GIVEN** a token response and a ticket with a short real expiration share the same session ID
- **WHEN** the ticket reaches its Redis expiration within a bounded wait
- **THEN** both providers can no longer retrieve the ticket
- **AND** the token response remains retrievable

#### Scenario: Complete session removal across providers
- **GIVEN** two providers share an indexed token session with a stored ticket
- **WHEN** one invokes the production session removal service
- **THEN** the other observes that the ticket, token response and session index entry are absent

### Requirement: Redis-backed session locks coordinate independent providers

Service-level integration tests MUST exercise the production Redis-backed session and session index locks using independent service providers. The suite MUST verify lock contention, cancellation and release, and concurrent session index additions and removals.

#### Scenario: A second provider waits for a shared session lock
- **GIVEN** one provider holds the lock for a session ID
- **WHEN** another provider attempts to acquire that same lock
- **THEN** it cannot acquire the lock until the first releases it
- **AND** it can acquire the lock within the configured bound after release

#### Scenario: A waiting lock acquisition is cancelled
- **GIVEN** a provider holds a session lock and another provider is waiting for it
- **WHEN** cancellation is requested for the waiting acquisition
- **THEN** the waiting acquisition stops without obtaining the lock
- **AND** the lock is subsequently available after its holder disposes it

#### Scenario: Concurrent index mutations from two providers
- **GIVEN** the providers have created a set of test sessions
- **WHEN** they concurrently add new sessions and remove existing ones
- **THEN** both providers observe every successfully added session and no successfully removed session in the index

### Requirement: Direct service integration scenarios are isolated and independently executable

The E2E project MUST provide independently executable real Redis service scenarios with bounded operations, distinct test session data and cleanup on success or failure. Direct service scenarios MUST use an isolated logical database in the existing Redis service and run without browser startup. Browser scenarios MUST use the running sample's session store.

#### Scenario: Select a direct service test
- **WHEN** a developer runs an individual storage or locking integration test
- **THEN** it initializes its own production service providers and verifies real Redis without starting a browser
- **AND** other development sessions and unrelated Redis data are preserved

#### Scenario: A persistence scenario fails
- **WHEN** a browser or direct service persistence assertion fails
- **THEN** cleanup is attempted for records created by that scenario and any TimeMachine override is restored
- **AND** unrelated session records, the Redis key ring and development volumes are preserved
