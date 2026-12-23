# sample-time-machine Specification

## Purpose

Provide a reusable, opt-in clock for sample hosts so developers and acceptance tests can control UTC time and scheduled work through HTTP.

## Requirements

### Requirement: Sample hosts can opt into a shared controllable clock

`Poc.TimeMachine` MUST provide an `IDateTimeProvider` implementation and a registration extension that replaces the host's default provider with one shared clock instance. Poc.Yarp MUST enable the override and map its control endpoints only when `TimeMachine__Enabled` is true. The default configuration MUST use ordinary system time and polling.

#### Scenario: Enable controllable time in Poc.Yarp
- **GIVEN** Poc.Yarp starts with `TimeMachine__Enabled=true`
- **WHEN** token handler services and the hosted scheduler resolve the time provider
- **THEN** they receive the same controllable clock used by the REST endpoints
- **AND** before setting a custom time, the clock returns current UTC time and delays follow elapsed real time

#### Scenario: Start without the override
- **WHEN** Poc.Yarp starts with the flag absent or false
- **THEN** it uses the standard time provider and ordinary polling
- **AND** the TimeMachine control endpoints are not mapped

### Requirement: REST endpoints control and report sample time

When enabled, the sample MUST expose `GET /TimeMachine/time`, `PUT /TimeMachine/time` and `DELETE /TimeMachine/time` to retrieve effective UTC time, set an explicit datetime and restore system time. The configured datetime MUST remain fixed until changed or reset. Updates MUST be thread-safe and visible to all consumers in the host process.

#### Scenario: Set and retrieve a datetime
- **WHEN** a caller sends `PUT /TimeMachine/time` with JSON `{"utcNow":"2026-12-23T12:30:00Z"}`
- **THEN** the clock returns that UTC instant and the request succeeds
- **AND** subsequent GET requests report the same instant and indicate the override is active

#### Scenario: Reject invalid datetime
- **GIVEN** a datetime was previously set
- **WHEN** a caller supplies missing or malformed datetime input or a datetime without an explicit UTC offset
- **THEN** the endpoint returns HTTP 400 and preserves the previous clock value

#### Scenario: Restore system time
- **WHEN** a caller sends `DELETE /TimeMachine/time`
- **THEN** the clock resumes returning current UTC time
- **AND** GET reports that the override is inactive

### Requirement: Advancing the clock releases due delays

The controllable clock MUST support cancellable delays based on its effective time. While time is fixed, setting a new time at or beyond a pending delay's deadline MUST release that delay. An unfinished delay MUST continue to wait until due or cancelled. Resetting the clock MUST resume real-time waiting for pending delays.

#### Scenario: Advance to a pending deadline
- **GIVEN** a polling delay is waiting for a simulated time one minute after the current time
- **WHEN** the caller advances time to or past that deadline
- **THEN** the waiting scheduler resumes promptly and performs a refresh cycle
- **AND** the next polling delay waits for its own interval from completion of that cycle

#### Scenario: Advance less than the remaining delay or set an earlier time
- **WHEN** the clock is set before a pending delay's deadline
- **THEN** the pending delay remains unfinished even if real time elapses while the clock is fixed

#### Scenario: Reset or stop while a virtual delay is pending
- **WHEN** the clock is reset to system time
- **THEN** the pending delay resumes normal real-time scheduling
- **AND** cancellation can interrupt a pending delay in either mode

#### Scenario: Observe scheduler readiness
- **WHEN** a caller retrieves the clock state through GET
- **THEN** the response reports the current effective UTC time, override status and earliest pending delay deadline if present, allowing a test to coordinate the next time change
