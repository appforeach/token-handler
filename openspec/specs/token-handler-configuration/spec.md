# token-handler-configuration Specification

## Purpose

Defines the required configuration and validation behavior for token handler registration and its shared token persistence and refresh infrastructure.

## Requirements

### Requirement: Redis configuration is required for token persistence
The token persistence and refresh infrastructure MUST require a non-empty Redis connection string in the cache options group and MUST fail options resolution when the value is absent or whitespace.

#### Scenario: Redis connection string is omitted
- **WHEN** token handler options are resolved with token persistence and refresh infrastructure configured without a Redis connection string in cache options
- **THEN** options resolution fails with an exception identifying the missing Redis connection string

#### Scenario: Redis connection string is configured
- **WHEN** the token persistence and refresh infrastructure is configured with a non-empty Redis connection string in cache options
- **THEN** the distributed cache uses that connection string for token persistence

### Requirement: BFF registration validates required OIDC settings
The BFF registration entry point MUST apply host-provided OIDC configuration to the named OIDC options after applying library defaults, and MUST validate that authority, client ID, and client secret are present in the configured options. The refresh worker MUST configure and validate the same required OIDC values without registering an authentication scheme.

#### Scenario: Required OIDC setting is missing in BFF registration
- **WHEN** BFF registration resolves its token handler settings with one or more required OIDC values missing from `ConfigureOidcOptions`
- **THEN** registration fails with an exception identifying each missing setting

#### Scenario: Required OIDC settings are present in BFF registration
- **WHEN** the BFF callback configures authority, client ID, and client secret
- **THEN** the named OIDC options contain those values and registration can resolve them successfully

#### Scenario: Host OIDC configuration overrides library defaults
- **WHEN** the BFF callback sets an OIDC option also assigned by the library
- **THEN** the resolved named OIDC options contain the host callback's value

#### Scenario: Host OIDC event handlers coexist with token session creation
- **WHEN** the BFF callback configures OIDC event handlers
- **THEN** host handlers run and successful token validation still creates the token handler session and cookie

#### Scenario: Refresh worker configures OIDC without authentication
- **WHEN** the refresh worker callback configures authority, client ID, and client secret
- **THEN** the refresh service can resolve those values from the named OIDC options without an OIDC authentication scheme being registered

#### Scenario: Required OIDC setting is missing in refresh worker registration
- **WHEN** refresh worker registration resolves its token handler settings with one or more required OIDC values missing from `ConfigureOidcOptions`
- **THEN** options resolution fails with an exception identifying each missing setting

### Requirement: Session cookie settings are configurable
The BFF MUST use the authentication cookie name and cookie attributes configured through token handler options when issuing the session cookie. Session lookup and logout MUST use the same configured cookie name. A Bearer Authorization value MUST NOT be interpreted as a session ID.

#### Scenario: Custom cookie settings are configured
- **GIVEN** token handler options specify a cookie name and cookie attributes
- **WHEN** a user completes OIDC authentication
- **THEN** the session cookie is issued with the configured name and attributes

#### Scenario: Custom cookie name is used throughout the session lifecycle
- **GIVEN** token handler options specify a custom authentication cookie name
- **WHEN** a request carries that cookie or logout is performed
- **THEN** the BFF reads the session from that cookie and deletes that cookie during logout

#### Scenario: Default cookie settings are used
- **GIVEN** the host does not override the cookie settings
- **WHEN** a user completes OIDC authentication
- **THEN** the session cookie is named `session-id` and has `HttpOnly`, `Secure`, and `SameSite=Lax`

#### Scenario: Bearer access token is not used as a session ID
- **GIVEN** a request has an `Authorization: Bearer` value but no configured session cookie
- **WHEN** the BFF resolves the session for token substitution or session authentication
- **THEN** the Bearer value is not looked up as a session ID and no session is resolved from it

#### Scenario: Cookie session is used when a Bearer header is also present
- **GIVEN** a request has a valid configured session cookie and an `Authorization: Bearer` header
- **WHEN** the BFF resolves the session
- **THEN** it resolves the session from the cookie
