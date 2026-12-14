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
The BFF MUST use the configured session cookie name when issuing, looking up, and deleting the session cookie. The session cookie MUST use the cookie attributes configured through the host's cookie authentication configuration. A Bearer Authorization value MUST NOT be interpreted as a session ID.

#### Scenario: Custom cookie settings are configured
- **GIVEN** token handler options specify a custom session cookie name and the host cookie configuration sets cookie attributes
- **WHEN** a user completes OIDC authentication
- **THEN** the session cookie is issued with the configured name and cookie attributes

#### Scenario: Custom cookie name is used throughout the session lifecycle
- **GIVEN** token handler options specify a custom session cookie name
- **WHEN** a request carries that cookie or logout is performed
- **THEN** the BFF reads the session from that cookie and deletes that cookie during logout

#### Scenario: Default cookie settings are used
- **GIVEN** the host does not override the cookie settings
- **WHEN** a user completes OIDC authentication
- **THEN** the session cookie is named `session-id`, has `HttpOnly` and `SameSite=Lax`, and is marked `Secure` when the request uses HTTPS

#### Scenario: Bearer access token is not used as a session ID
- **GIVEN** a request has an `Authorization: Bearer` value but no configured session cookie
- **WHEN** the BFF resolves the session for token substitution or session authentication
- **THEN** the Bearer value is not looked up as a session ID and no session is resolved from it

#### Scenario: Cookie session is used when a Bearer header is also present
- **GIVEN** a request has a valid configured session cookie and an `Authorization: Bearer` header
- **WHEN** the BFF resolves the session
- **THEN** it resolves the session from the cookie

### Requirement: Cookie authentication is the default scheme and OIDC login is explicit
The BFF MUST use cookie authentication as its default authentication scheme. The BFF authorize endpoint MUST explicitly challenge the configured OIDC scheme to start identity-provider login.

#### Scenario: An authorize request starts OIDC login
- **WHEN** an unauthenticated user requests the configured authorize endpoint
- **THEN** the BFF challenges the OIDC scheme and redirects the user to the identity provider

#### Scenario: An authorize request does not request a persistent ticket by default
- **WHEN** the authorize endpoint creates its OIDC challenge
- **THEN** the authentication properties do not mark the local cookie ticket persistent

#### Scenario: A default challenge uses cookie authentication
- **WHEN** an endpoint issues an unqualified challenge
- **THEN** the cookie scheme handles the challenge using its configured login path

### Requirement: Cookie authentication options are configurable
The BFF MUST allow hosts to configure cookie authentication options through token handler configuration after library defaults are applied. Sliding expiration MUST be enabled by default, and the host configuration MUST be able to override it.

#### Scenario: Default sliding expiration is enabled
- **WHEN** the BFF is registered without a host cookie configuration callback
- **THEN** sliding expiration is enabled

#### Scenario: Host configures cookie authentication options
- **GIVEN** a host cookie configuration callback sets cookie authentication options
- **WHEN** the BFF resolves the cookie authentication options
- **THEN** the resolved options contain the host values, including an override of the sliding-expiration setting

### Requirement: Sliding authentication-cookie renewal renews the session cookie
By default, the BFF MUST issue browser-session authentication and session cookies without persistence attributes. When sliding expiration renews the authentication ticket, the BFF MUST reissue the configured session cookie when the request contains a non-empty session cookie, regardless of whether its server-side session remains available, using the configured cookie attributes.

#### Scenario: Authentication ticket is renewed after the sliding threshold
- **GIVEN** a valid authentication cookie and a non-empty configured session cookie
- **WHEN** the sliding-expiration threshold is reached
- **THEN** the response renews the authentication ticket and reissues the session cookie without `Expires` or `Max-Age`

#### Scenario: Authentication ticket is not renewed before the sliding threshold
- **GIVEN** a valid authentication cookie and a configured session cookie
- **WHEN** the sliding-expiration threshold has not been reached
- **THEN** the response does not reissue the session cookie

#### Scenario: Sliding renewal has no resolvable token-handler session
- **GIVEN** an authentication cookie and a non-empty session cookie that does not identify a stored token-handler session
- **WHEN** the sliding-expiration threshold is reached
- **THEN** the response reissues the session cookie without `Expires` or `Max-Age`

#### Scenario: Sliding renewal has no session cookie
- **GIVEN** a valid authentication cookie and no configured session cookie in the request
- **WHEN** the sliding-expiration threshold is reached
- **THEN** the response does not issue a session cookie

### Requirement: Endpoint routes are configured at BFF registration
The token handler options MUST hold the route prefix and the authorize, logout, and userinfo paths of the token handler endpoints, set in the same BFF registration callback as the other token handler settings. That callback MUST be the only place to configure these routes. The defaults MUST be prefix `/TokenHandler` with paths `authorize`, `logout`, and `userinfo`.

#### Scenario: Default routes are used
- **GIVEN** the BFF registration does not change the endpoint routes
- **WHEN** the host adds the token handler to its request pipeline
- **THEN** the endpoints are served at `/TokenHandler/authorize`, `/TokenHandler/logout`, and `/TokenHandler/userinfo`

#### Scenario: Custom routes are set at registration
- **GIVEN** the BFF registration sets the route prefix to `/bff` and the authorize, logout, and userinfo paths to `login`, `signout`, and `me`
- **WHEN** the host adds the token handler to its request pipeline
- **THEN** the endpoints are served at `/bff/login`, `/bff/signout`, and `/bff/me`

#### Scenario: A custom route replaces the default one
- **GIVEN** the BFF registration sets the route prefix to `/bff` and the authorize path to `login`
- **WHEN** an anonymous browser requests `/bff/login` and then `/TokenHandler/authorize`
- **THEN** `/bff/login` starts the OIDC login, and `/TokenHandler/authorize` is not handled by the token handler

### Requirement: One pipeline call adds the session middleware and the endpoints
Adding the token handler to the host's request pipeline MUST, in a single call, enable session token substitution and map the authorize, logout, and userinfo endpoints at the configured routes. The library MUST NOT offer a separate way to map the endpoints.

#### Scenario: The pipeline call maps the endpoints
- **GIVEN** a BFF host that registered the token handler and added it to its pipeline with the single call
- **WHEN** an anonymous browser requests the authorize route
- **THEN** the BFF starts the OIDC login

#### Scenario: The pipeline call substitutes the access token
- **GIVEN** a BFF host that registered the token handler and added it to its pipeline with the single call
- **WHEN** a request to a proxied route carries a valid session cookie
- **THEN** the request is forwarded with the session's access token as its `Authorization: Bearer` value

### Requirement: Endpoint route settings are validated when the token handler is added to the pipeline
Adding the token handler to the request pipeline MUST fail at startup with an exception that names each offending endpoint setting when the route prefix is null, a path is empty or whitespace, or two paths are the same once case and leading or trailing slashes are ignored.

#### Scenario: Route prefix is null
- **GIVEN** the BFF registration sets the route prefix to null
- **WHEN** the host adds the token handler to its request pipeline
- **THEN** the call fails with an exception naming the route prefix setting

#### Scenario: A path is empty
- **GIVEN** the BFF registration sets one endpoint path to an empty or whitespace value
- **WHEN** the host adds the token handler to its request pipeline
- **THEN** the call fails with an exception naming that path setting

#### Scenario: Two paths are the same
- **GIVEN** the BFF registration sets the logout path to `/Logout/` while the authorize path is `logout`
- **WHEN** the host adds the token handler to its request pipeline
- **THEN** the call fails with an exception naming both path settings and the shared path

### Requirement: Adding the token handler to the pipeline resolves the required configuration
When a host that registered the BFF adds the token handler to its request pipeline, the call MUST resolve the token handler options, so missing required Redis or OIDC settings MUST fail the host at startup rather than on the first request.

#### Scenario: Required setting is missing when the pipeline is built
- **GIVEN** the BFF registration omits the Redis connection string or a required OIDC setting
- **WHEN** the host adds the token handler to its request pipeline
- **THEN** the call fails with the exception identifying each missing setting
