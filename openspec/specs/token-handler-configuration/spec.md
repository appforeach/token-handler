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
The BFF MUST use the configured session cookie name when issuing, looking up, and deleting the session cookie. The browser cookie MUST use the configured `CookieOptions` attributes, and its identifier MUST resolve to a server-side authentication ticket and token session. A Bearer Authorization value MUST NOT be interpreted as a session ID.

#### Scenario: Configured cookie attributes are used
- **GIVEN** token handler options configure cookie security, SameSite, MaxAge, HttpOnly, and ticket lifetime
- **WHEN** a user completes OIDC authentication
- **THEN** the browser cookie uses those configured attributes and its value identifies the server-side ticket and token session

#### Scenario: Custom cookie name is used throughout the session lifecycle
- **GIVEN** token handler options specify a custom session cookie name
- **WHEN** a request carries that cookie or logout is performed
- **THEN** the BFF reads the session from that cookie and deletes that cookie during logout

#### Scenario: Default cookie settings are used
- **GIVEN** the host does not override the cookie settings
- **WHEN** a user completes OIDC authentication
- **THEN** the session cookie is named `session-id`, has `HttpOnly`, `SameSite=Lax`, and `Secure`, and has a `Max-Age` equal to the configured ticket lifetime

#### Scenario: Bearer access token is not used as a session ID
- **GIVEN** a request has an `Authorization: Bearer` value but no configured session cookie
- **WHEN** the BFF resolves the session for token substitution or session authentication
- **THEN** the Bearer value is not looked up as a session ID and no session is resolved from it

#### Scenario: Cookie session is used when a Bearer header is also present
- **GIVEN** a request has a valid configured session cookie and an `Authorization: Bearer` header
- **WHEN** the BFF resolves the session
- **THEN** it resolves the session from the cookie

### Requirement: Cookie authentication is the default scheme and OIDC login is explicit
The BFF MUST use cookie authentication as its default authentication scheme. The BFF login endpoint MUST explicitly challenge the configured OIDC scheme to start identity-provider login.

#### Scenario: A login request starts OIDC login
- **WHEN** an unauthenticated user requests the configured login endpoint
- **THEN** the BFF challenges the OIDC scheme and redirects the user to the identity provider

#### Scenario: A login request does not request a persistent ticket by default
- **WHEN** the login endpoint creates its OIDC challenge
- **THEN** the authentication properties do not mark the local cookie ticket persistent

#### Scenario: A default challenge uses cookie authentication
- **WHEN** an endpoint issues an unqualified challenge
- **THEN** the cookie scheme handles the challenge using its configured login path

### Requirement: Cookie authentication options are configurable
The BFF MUST expose cookie attributes and ticket lifetime through token handler cookie options, apply them to cookie authentication, and enable sliding expiration by default. `MaxAge` MUST default to the configured `ExpireTimeSpan`.

#### Scenario: Default sliding expiration and MaxAge are configured
- **WHEN** the BFF is registered without a host cookie configuration callback
- **THEN** sliding expiration is enabled and `MaxAge` equals `ExpireTimeSpan`

#### Scenario: Host configures cookie options
- **GIVEN** the host sets cookie attributes, `ExpireTimeSpan`, or sliding expiration in token handler options
- **WHEN** the BFF resolves the cookie authentication options
- **THEN** the resolved cookie authentication options contain those values

### Requirement: Sliding authentication-cookie renewal renews the session cookie
When sliding expiration renews an authentication ticket, the BFF MUST renew the server-side ticket under the same token session ID and issue the cookie with the configured cookie attributes and lifetime. The renewal MUST NOT create a new token session.

#### Scenario: Authentication ticket is renewed after the sliding threshold
- **GIVEN** a valid authentication cookie and a non-empty configured session cookie
- **WHEN** the sliding-expiration threshold is reached
- **THEN** the ticket is renewed under the existing session ID and the cookie is reissued with configured attributes and MaxAge

#### Scenario: Authentication ticket is not renewed before the sliding threshold
- **GIVEN** a valid authentication cookie and a configured session cookie
- **WHEN** the sliding-expiration threshold has not been reached
- **THEN** the response does not reissue the session cookie

#### Scenario: Sliding renewal has no session cookie
- **GIVEN** a valid authentication cookie and no configured session cookie in the request
- **WHEN** the sliding-expiration threshold is reached
- **THEN** the response does not issue a session cookie

#### Scenario: Renewed ticket retains the session identifier
- **GIVEN** a valid authentication cookie whose ticket is renewed
- **WHEN** the renewed ticket is stored
- **THEN** the cookie continues to identify the same token session

### Requirement: OIDC event handling creates token sessions
Successful OIDC token validation MUST create the token session and establish its identifier on the authentication ticket before the ticket is stored. The token handler's OIDC event implementation replaces event callbacks supplied through `ConfigureOidcOptions`.

#### Scenario: Successful token validation creates and associates a session
- **GIVEN** OIDC token validation succeeds with a token endpoint response
- **WHEN** the token handler processes the validation event
- **THEN** it creates a token session and associates that session ID with the authentication ticket

#### Scenario: Host event callback is replaced
- **GIVEN** the host assigns OIDC event callbacks through `ConfigureOidcOptions`
- **WHEN** the named OIDC options are resolved
- **THEN** the token handler event implementation is installed and the host event callbacks are not invoked

### Requirement: Authentication tickets are stored server-side
The BFF MUST store authentication tickets server-side behind an opaque cookie identifier. The ticket store key MUST be the token session ID. Removing a stored ticket during sign-out MUST also remove its token response and session index entry.

#### Scenario: Ticket is stored using the token session ID
- **GIVEN** OIDC validation has created a token session and associated its ID with the ticket
- **WHEN** cookie authentication stores the ticket
- **THEN** the ticket store uses that token session ID as the store key

#### Scenario: Ticket is retrieved using the opaque cookie
- **GIVEN** a browser presents a valid opaque session cookie
- **WHEN** cookie authentication retrieves the ticket
- **THEN** the ticket store resolves the ticket using the cookie's session ID

#### Scenario: Ticket renewal preserves its key
- **GIVEN** cookie authentication renews a stored ticket
- **WHEN** the ticket store renews the ticket
- **THEN** it retains the existing token session ID as the key

#### Scenario: Ticket removal removes the associated session
- **GIVEN** a stored ticket is removed during sign-out
- **WHEN** the ticket store processes removal
- **THEN** the ticket, token response, and session index entry for that session ID are removed

### Requirement: Server-side authentication tickets are cryptographically protected
The BFF MUST encrypt and integrity-protect stored authentication tickets on creation and renewal. Protection MUST bind each ticket to its token session ID. An unreadable or unverifiable ticket MUST be treated as an unavailable session.

#### Scenario: Login stores a protected ticket
- **WHEN** a user signs in
- **THEN** the stored ticket is protected under the existing token session ID and retains its configured expiration

#### Scenario: Sliding renewal stores a protected ticket
- **WHEN** a ticket is renewed
- **THEN** the renewed ticket is protected and keeps its existing token session ID and renewed expiration

#### Scenario: BFF instances share protected tickets
- **GIVEN** two BFF instances share the ticket cache and use compatible Data Protection keys and application configuration
- **WHEN** one stores a protected ticket and the other receives its valid session cookie before the ticket expires
- **THEN** the receiving instance restores the stored ticket

#### Scenario: Protected ticket fails verification
- **WHEN** the stored protected ticket has been altered, copied from another session, or cannot be decrypted with the available key ring
- **THEN** the request proceeds without an authenticated token handler session

#### Scenario: An existing unprotected ticket is unavailable after upgrading
- **WHEN** a session presents a valid cookie but its cached ticket is unprotected
- **THEN** the request proceeds without an authenticated token handler session

### Requirement: Data Protection keys are shared through Redis
The BFF MUST persist ASP.NET Core Data Protection keys in Redis using the connection string configured in `CacheOptions`, so instances using the same Redis store can protect and unprotect authentication cookies.

#### Scenario: Data Protection keys use configured Redis
- **GIVEN** a valid Redis connection string is configured in cache options
- **WHEN** the BFF configures its Data Protection provider
- **THEN** key material is persisted to the configured Redis store

#### Scenario: Multiple instances share cookie protection keys
- **GIVEN** two BFF instances use the same Redis key store and compatible Data Protection application configuration
- **WHEN** one instance issues an authentication cookie and the other receives it
- **THEN** the receiving instance can unprotect the cookie

### Requirement: Endpoint routes are configured at BFF registration
The token handler options MUST hold the route prefix and endpoint paths, configured in the BFF registration callback. The defaults MUST be prefix `/TokenHandler` and paths `login`, `logout`, and `userinfo`. Each route name MUST consist of the prefix without outer slashes, a dot, and the corresponding configured path with outer slashes removed.

#### Scenario: Default routes are used
- **GIVEN** the BFF registration does not change the endpoint routes
- **WHEN** the host adds the token handler to its request pipeline
- **THEN** the endpoints are served at `/TokenHandler/login`, `/TokenHandler/logout`, and `/TokenHandler/userinfo` with names `TokenHandler.login`, `TokenHandler.logout`, and `TokenHandler.userinfo`

#### Scenario: Custom routes are set at registration
- **GIVEN** the BFF registration sets the route prefix to `/bff` and paths to `sign-in`, `signout`, and `me`
- **WHEN** the host adds the token handler to its request pipeline
- **THEN** the endpoints are served at `/bff/sign-in`, `/bff/signout`, and `/bff/me` with names `bff.sign-in`, `bff.signout`, and `bff.me`

#### Scenario: Outer path slashes are removed from route names
- **GIVEN** the BFF registration sets the logout path to `/signed-out/`
- **WHEN** the host adds the token handler to its request pipeline
- **THEN** the logout endpoint route name is `TokenHandler.signed-out`

#### Scenario: A custom route replaces the default one
- **GIVEN** the BFF registration sets the route prefix to `/bff` and the login path to `sign-in`
- **WHEN** an anonymous browser requests `/bff/sign-in` and then `/TokenHandler/login`
- **THEN** `/bff/sign-in` starts the OIDC login, and `/TokenHandler/login` is not handled by the token handler

### Requirement: One pipeline call adds the session middleware and the endpoints
Adding the token handler to the host's request pipeline MUST, in a single call, enable session token substitution and map the login, logout, and userinfo endpoints at the configured routes. The library MUST NOT offer a separate way to map the endpoints.

#### Scenario: The pipeline call maps the endpoints
- **GIVEN** a BFF host that registered the token handler and added it to its pipeline with the single call
- **WHEN** an anonymous browser requests the login route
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
- **THEN** the call fails with an exception naming that setting

#### Scenario: Two paths are the same
- **GIVEN** the BFF registration sets the logout path to `/Logout/` while the login path is `logout`
- **WHEN** the host adds the token handler to its request pipeline
- **THEN** the call fails with an exception naming both path settings and the shared path

### Requirement: Adding the token handler to the pipeline resolves the required configuration
When a host that registered the BFF adds the token handler to its request pipeline, the call MUST resolve the token handler options, so missing required Redis or OIDC settings MUST fail the host at startup rather than on the first request.

#### Scenario: Required setting is missing when the pipeline is built
- **GIVEN** the BFF registration omits the Redis connection string or a required OIDC setting
- **WHEN** the host adds the token handler to its request pipeline
- **THEN** the call fails with the exception identifying each missing setting

### Requirement: BFF requests resolve access tokens through a replaceable token service
`AddTokenHandler` MUST expose a replaceable `ITokenService` for request-time access-token lookup and refresh.

#### Scenario: A BFF host supplies its own token service
- **GIVEN** a BFF host registers its own `ITokenService` before calling `AddTokenHandler`
- **WHEN** a proxied request resolves an authenticated session
- **THEN** the middleware uses the host's service to obtain the access token

#### Scenario: A required request-time refresh fails
- **GIVEN** a proxied request resolves a session whose access token requires refresh
- **WHEN** the default token service cannot refresh the token
- **THEN** the service returns no access token and the middleware returns HTTP 401

### Requirement: Token storage can create a session ID
`ITokenStorageService` MUST allow callers to store an initial token response without supplying a session ID.

#### Scenario: A caller stores an initial token response
- **WHEN** a caller uses the `StoreAsync` overload without a session ID
- **THEN** storage generates a session ID, saves and indexes the token response under that ID, and returns it

### Requirement: Token and ticket storage have separate contracts
The library MUST expose `ITokenStorageService` for token responses and session enumeration, and `ITicketStorageService` for stored authentication ticket bytes. Ticket operations MUST NOT be members of `ITokenStorageService`.

#### Scenario: A caller stores and retrieves tokens
- **WHEN** a caller uses `ITokenStorageService` with a session ID
- **THEN** it can store and retrieve the session's token response and enumerate indexed session IDs

#### Scenario: A caller stores and retrieves a ticket
- **WHEN** a caller uses `ITicketStorageService` with a session ID and expiration
- **THEN** it can store and retrieve the ticket bytes under that ID with the supplied expiration

### Requirement: Existing server-side sessions remain readable after storage separation
The library MUST continue to resolve previously stored token responses and protected tickets using their existing session IDs and expiration behavior.

#### Scenario: Session was created before the storage split
- **GIVEN** a session's token response and protected ticket were stored before the change
- **WHEN** a valid cookie for that session is presented after the change
- **THEN** the BFF retrieves the ticket and token response for the same session ID
