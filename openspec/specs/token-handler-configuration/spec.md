# token-handler-configuration Specification

## Purpose

Defines the required configuration and validation behavior for token handler registration and its shared token persistence and refresh infrastructure.

## Requirements

### Requirement: Redis configuration is required for token persistence
The token persistence and refresh infrastructure MUST require a non-empty Redis connection string in the cache options group and MUST fail options resolution when the value is absent or whitespace. The default infrastructure MUST use the same configured distributed Redis cache for token responses, authentication tickets and the session index, with a distributed index lock using the same Redis configuration.

#### Scenario: Redis connection string is omitted
- **WHEN** token handler options are resolved with token persistence and refresh infrastructure configured without a Redis connection string in cache options
- **THEN** options resolution fails with an exception identifying the missing Redis connection string

#### Scenario: Redis connection string is configured
- **WHEN** the token persistence and refresh infrastructure is configured with a non-empty Redis connection string in cache options
- **THEN** the distributed cache uses that connection string for token and ticket persistence and session indexing

#### Scenario: The BFF and worker configure the same Redis store
- **WHEN** BFF and worker instances register the default token handler infrastructure with the same Redis configuration
- **THEN** they use the same Redis database for the session index and its distributed lock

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

### Requirement: Token handler session authentication uses the existing cookie scheme
The BFF MUST use its existing cookie authentication scheme to authenticate token handler sessions and MUST NOT register a separate session authentication scheme or create a synthetic session identity. Userinfo MUST explicitly require cookie authentication and MUST respond with HTTP 401 instead of a login redirect when the request lacks a valid session.

#### Scenario: BFF authentication schemes are registered
- **WHEN** a host registers the token handler
- **THEN** the library registers cookie and OIDC authentication without a separate `TokenHandlerSession` scheme

#### Scenario: Userinfo is requested without a valid cookie ticket
- **WHEN** a browser requests userinfo without a cookie or with a cookie whose authentication ticket is unavailable, expired, or invalid
- **THEN** the response is HTTP 401 without a login redirect

#### Scenario: Another authentication scheme authenticates the request
- **WHEN** a request to userinfo carries a bearer token or another authenticated identity but lacks a valid token handler cookie ticket
- **THEN** the response is HTTP 401

#### Scenario: Host configures a fallback authorization policy
- **WHEN** userinfo is requested on a host with a fallback authorization policy
- **THEN** userinfo uses its explicit cookie policy and still returns HTTP 401 for a missing session

#### Scenario: Login has no valid session
- **WHEN** a browser requests the login endpoint without a valid session
- **THEN** the endpoint can start OIDC authentication

#### Scenario: Logout has no available token session
- **WHEN** a browser posts to logout with a stale cookie or without a token session
- **THEN** local logout clears the cookie if present and redirects to the configured post-logout destination

### Requirement: Userinfo requires a usable token session
Userinfo MUST require both a valid authenticated cookie ticket with a session ID and an available token session with a usable access token. The existing session middleware MUST perform its normal request-time access token lookup and refresh before userinfo executes. Userinfo MUST return HTTP 401 if the token response is missing when it reads the session.

#### Scenario: Token response is missing
- **GIVEN** a valid cookie ticket identifies a session whose token response is absent
- **WHEN** the browser requests userinfo
- **THEN** the response is HTTP 401

#### Scenario: Access token cannot be refreshed
- **GIVEN** the cookie session has an access token that requires refresh and the refresh service returns no usable token
- **WHEN** the browser requests userinfo
- **THEN** the response is HTTP 401 and the profile service is not invoked

#### Scenario: Cookie ticket does not identify a token session
- **WHEN** userinfo is requested with an authenticated cookie ticket without the token handler session identifier
- **THEN** the response is HTTP 401

### Requirement: Userinfo reflects the current stored ID token
Userinfo MUST return profile information derived from the latest ID token in the session's stored token response, including changes made by successful token refresh. The service MUST use raw ID token claim names and the configured OIDC role claim type, independently of the claims on the authenticated cookie ticket.

#### Scenario: Stored ID token differs from the cookie principal
- **GIVEN** the authenticated cookie ticket has older profile or role claims than the stored ID token
- **WHEN** userinfo is requested with a usable token session
- **THEN** it returns the profile and roles from the stored ID token

#### Scenario: Request-time refresh replaces the ID token
- **GIVEN** the session requires access token refresh and refresh succeeds with an updated ID token
- **WHEN** the browser requests userinfo
- **THEN** the same response uses the newly stored ID token claims

#### Scenario: Profile JSON retains its contract
- **WHEN** userinfo succeeds
- **THEN** the JSON contains `sub`, `preferred_username`, `name`, `given_name`, `family_name`, `email`, `email_verified`, and `roles`, with null missing profile fields, distinct configured roles or an empty array, and `Cache-Control: no-store`

#### Scenario: Stored ID token is unavailable or unreadable
- **GIVEN** a usable token session has a missing or unreadable ID token
- **WHEN** the browser requests userinfo
- **THEN** the response is successful with null profile fields and an empty roles array

### Requirement: OIDC correlation failures end the login attempt gracefully
The BFF MUST reject OIDC callbacks that fail correlation validation and handle the failure without an unhandled exception. Recovery MUST return the browser to the configured login failure destination or, if absent, respond with HTTP 400 and a message explaining how to retry. Recovery MUST require an explicit new login request to restart authentication.

#### Scenario: Correlation cookie expires before login completes
- **GIVEN** a browser started OIDC login and its correlation cookie is no longer available
- **WHEN** the identity provider returns the original state to the BFF callback
- **THEN** the callback is rejected and the recovery response is returned without creating a token session or issuing a session cookie

#### Scenario: Recovery destination is configured
- **GIVEN** `LoginFailureRedirectUri` is configured
- **WHEN** OIDC correlation validation fails
- **THEN** the BFF returns HTTP 302 with that exact configured destination and `Cache-Control: no-store`
- **AND** unauthenticated callback values, the original return URL, and exception details do not influence the destination

#### Scenario: Recovery destination is omitted
- **WHEN** OIDC correlation validation fails with no configured recovery destination
- **THEN** the BFF returns HTTP 400 with a readable message directing the user to return to the application and start login again, with `Cache-Control: no-store`

#### Scenario: Browser starts a new login after recovery
- **WHEN** the user explicitly requests the login endpoint again after a failed correlation check
- **THEN** the BFF issues a fresh OIDC challenge with new correlation state and the normal successful login flow is available

#### Scenario: An unrelated OIDC failure occurs
- **WHEN** OIDC authentication fails for a reason other than correlation validation, such as a token exchange or storage failure
- **THEN** the existing remote authentication failure behavior applies

#### Scenario: An existing session is present during a failed login
- **WHEN** a callback fails correlation while the browser also has a valid token handler session
- **THEN** recovery preserves that existing session

### Requirement: Login failure destination is configurable and validated
The BFF MUST expose an optional `LoginFailureRedirectUri` through `TokenHandlerOptions`, defaulting to null. A supplied destination MUST be a local path or an absolute HTTP or HTTPS URL. Invalid values MUST fail options resolution with an error identifying the setting.

#### Scenario: Host configures its recovery page
- **WHEN** the host sets `LoginFailureRedirectUri` to `/login-error` or `https://frontend.example/login-error?reason=login_failed`
- **THEN** options resolution succeeds and recovery uses the configured value

#### Scenario: Host configures an invalid recovery destination
- **WHEN** the host supplies an empty or whitespace value, an invalid relative path, a protocol-relative URL, a slash-backslash path, a URL with control characters, or an unsupported URL scheme
- **THEN** options resolution fails and identifies `TokenHandlerOptions.LoginFailureRedirectUri`

### Requirement: Login return destinations are configurable

The BFF MUST allow well-formed local absolute paths as the login endpoint's request-supplied `returnUrl`. An absolute HTTP(S) return URL MUST match at least one host-configured `AllowedRedirectUrls` prefix. An empty or omitted list MUST permit local destinations only. A missing, ambiguous, malformed or disallowed destination MUST fall back to `/` and continue OIDC authentication.

#### Scenario: An empty allowlist permits local paths

- **GIVEN** no allowed redirect prefixes are configured
- **WHEN** a caller supplies `/home?tab=profile#details` as its return URL
- **THEN** the successful OIDC login returns the browser to the supplied destination including query and fragment

#### Scenario: An empty allowlist rejects external URLs

- **GIVEN** no allowed redirect prefixes are configured
- **WHEN** a caller supplies `https://frontend.example/home` as its return URL
- **THEN** login completes with `/` as its return destination

#### Scenario: An allowed external prefix matches a return path

- **GIVEN** allowed prefixes include `https://frontend.example/app`
- **WHEN** a caller requests `https://frontend.example/app/orders?sort=date#latest`
- **THEN** the supplied destination is retained and used after successful login

#### Scenario: Local paths remain available with an external allowlist

- **GIVEN** allowed prefixes include `https://frontend.example/app`
- **WHEN** a caller requests `/dashboard/profile`
- **THEN** the local destination is retained and used after successful login

#### Scenario: A return destination falls outside its allowed prefix

- **GIVEN** the only allowed prefix is `https://frontend.example/app`
- **WHEN** the return URL has a different scheme, host, port or path outside `/app`, including `https://frontend.example/application`
- **THEN** login completes with `/` as its return destination

#### Scenario: An invalid return destination is supplied

- **WHEN** the return URL is omitted, empty, duplicated, a bare relative path, protocol-relative, contains backslashes or control characters, contains URL credentials, or uses an unsupported scheme
- **THEN** the BFF starts OIDC login with `/` as its return destination regardless of the allowlist

#### Scenario: Callback query attempts to change the destination

- **GIVEN** a login challenge carries a validated return destination
- **WHEN** the OIDC callback completes successfully with a different return URL in its query
- **THEN** the browser is directed to the destination selected when the challenge was issued

### Requirement: Allowed redirect prefixes are matched structurally

The BFF MUST match absolute prefixes to destinations with an identical scheme, hostname and effective port. It MUST match normalized paths at a segment boundary with case-sensitive path comparison. Prefix validation MUST prevent ambiguity from malformed URI syntax and path traversal.

#### Scenario: A hostname lookalike or alternate port is supplied

- **GIVEN** the prefix `https://frontend.example` is configured
- **WHEN** the caller requests `https://frontend.example.evil.test/app`, `https://frontend.example@evil.test/app`, or `https://frontend.example:8443/app`
- **THEN** the destination is rejected

#### Scenario: Normalized path escapes the configured prefix

- **GIVEN** the prefix `https://frontend.example/app` is configured
- **WHEN** the caller requests `https://frontend.example/app/../other` or an equivalent encoded traversal outside the prefix
- **THEN** the destination is rejected

#### Scenario: An origin prefix is configured

- **GIVEN** the prefix `https://FRONTEND.example:443` is configured
- **WHEN** the caller requests `https://frontend.example/home`
- **THEN** the destination is accepted

### Requirement: Redirect prefix configuration is validated

Each configured redirect prefix MUST be a valid absolute HTTP(S) URL, without credentials, query, fragment, wildcard or ambiguous path syntax. Invalid entries MUST cause options resolution to fail with an error identifying `AllowedRedirectUrls`.

#### Scenario: A malformed prefix is configured

- **WHEN** a host configures a blank entry, local path, protocol-relative URL, wildcard host, non-HTTP(S) URL or a prefix containing a query or fragment
- **THEN** adding the token handler to the BFF pipeline fails with a configuration error identifying the invalid prefix

### Requirement: Login callers can supply approved OIDC authorization parameters

The BFF MUST expose an initially empty `AllowedOidcParameters` list of host-approved query parameter names. For a login challenge, a nonblank single value for each configured name MUST be forwarded to the identity provider using the configured parameter name. Unlisted, absent, blank and ambiguous repeated query values MUST be ignored. Approved supplied values MUST override host defaults for that challenge only.

#### Scenario: A caller supplies an approved authentication parameter

- **GIVEN** the host allows `acr_values` and `kc_idp_hint`
- **WHEN** the caller requests login with `acr_values=example%20mfa&kc_idp_hint=partner&unused=ignored`
- **THEN** the identity provider receives `acr_values` with the value `example mfa` and `kc_idp_hint` with the value `partner`
- **AND** neither the unlisted parameter nor the login return URL is forwarded as an authorization parameter

#### Scenario: Forwarding is disabled by default

- **GIVEN** the configured allowed OIDC parameters list is empty
- **WHEN** a login request supplies `acr_values`, `prompt` or other additional query parameters
- **THEN** the caller-supplied values do not change the authorization request

#### Scenario: Values are scoped to one challenge

- **GIVEN** the host sets an OIDC default for `acr_values` and permits callers to supply that parameter
- **WHEN** one caller supplies an alternate value and another omits it
- **THEN** the first authorization request gets the supplied value and the second gets the host default

#### Scenario: An approved parameter is empty or repeated

- **WHEN** the caller supplies an empty, whitespace-only or repeated approved parameter
- **THEN** the authorization request retains the host default for that parameter or omits it when no default is set

### Requirement: OIDC parameter forwarding preserves authorization protocol protections

The host MUST be able to configure authentication hints and provider-specific extension parameters without permitting callers to replace protocol-owned values, token endpoint credentials, the configured scopes or the return URL. Invalid or reserved parameter names MUST fail options resolution. Forwarding MUST work with both ordinary and supported pushed authorization requests.

#### Scenario: A caller attempts to override protocol parameters

- **WHEN** a login request supplies its own `client_id`, `redirect_uri`, `response_type`, `state`, `nonce` or `code_challenge`
- **THEN** the authorization request uses the OIDC handler's configured and generated values

#### Scenario: A host attempts to allow reserved names

- **WHEN** host configuration includes reserved names such as `redirect_uri`, `state`, `scope`, `request_uri`, `client_secret` or `returnUrl` in the forwarded parameter list
- **THEN** options resolution fails and identifies `AllowedOidcParameters`

#### Scenario: An identity provider advertises pushed authorization requests

- **GIVEN** pushed authorization requests are enabled and the identity provider supports them
- **WHEN** the login request supplies an approved OIDC parameter
- **THEN** the pushed authorization request contains that parameter and the OIDC handler continues its normal flow

#### Scenario: A user completes authentication using forwarded parameters

- **WHEN** the identity provider successfully authenticates the user and the OIDC callback validates
- **THEN** the BFF creates the server-side token session and opaque cookie and returns the user to the selected destination
- **AND** forwarding does not itself authenticate a user or make an unsuccessful OIDC callback succeed

### Requirement: OIDC name and role claim mapping is configurable
The BFF MUST default to `preferred_username` for the identity name and `roles` for the role claim type, retaining ASP.NET Core's default inbound claim mapping. Hosts MUST be able to override the name claim type, role claim type, and inbound claim mapping via `ConfigureOidcOptions`.

#### Scenario: Host leaves claim settings at their defaults
- **WHEN** BFF registration resolves the named OIDC options without host claim mapping overrides
- **THEN** the name claim type is `preferred_username`, the role claim type is `roles`, and inbound claim mapping uses ASP.NET Core's default

#### Scenario: Host configures provider-specific claim types
- **WHEN** the host sets the name claim type to `email`, the role claim type to `custom_roles`, and disables inbound claim mapping through `ConfigureOidcOptions`
- **THEN** the resolved OIDC options contain all three host values
- **AND** a successful login with those ID token claims produces a cookie principal whose name and role checks use those claims
- **AND** userinfo returns roles from `custom_roles` in the latest stored ID token

### Requirement: The sample BFF uses raw Keycloak name and role claims
Poc.Yarp MUST configure OIDC to preserve raw claim names and use `preferred_username` and `roles` for the principal name and role type. The sample Keycloak realm MUST issue permitted assigned realm roles for the BFF in a top-level multivalued `roles` claim in its ID token.

#### Scenario: A sample user logs in with an assigned role
- **GIVEN** the imported sample realm issues an ID token for the `bff` client for user `test` with the `user` realm role
- **WHEN** Poc.Yarp completes OIDC login and authenticates a subsequent request using the session cookie
- **THEN** the principal's name is `test` and its `IsInRole("user")` check returns true
- **AND** userinfo returns `user` in the roles array

#### Scenario: A sample user lacks a role
- **GIVEN** user `test` has no `admin` realm role
- **WHEN** Poc.Yarp authenticates the user's session
- **THEN** the principal's `IsInRole("admin")` check returns false and userinfo does not list `admin`

### Requirement: Refresh decisions and polling use the replaceable time provider

The token handler MUST use its registered `IDateTimeProvider` for refresh-time comparisons and for the hosted refresh scheduler's polling delays. The default provider MUST use system UTC time and elapsed real-time delays. Custom providers MUST implement both clock reads and cancellable delays.

#### Scenario: Ordinary hosted refresh
- **GIVEN** the default time provider and an enabled refresh worker with a positive polling interval
- **WHEN** a refresh cycle finishes
- **THEN** the scheduler waits for the configured interval before starting the next cycle
- **AND** cancellation interrupts the wait and stops scheduling further cycles

#### Scenario: Host replaces the time provider
- **GIVEN** a BFF or standalone worker registers a custom provider with controllable delays
- **WHEN** the worker performs a refresh cycle and the provider completes the following polling delay
- **THEN** the worker starts the next cycle using that same provider for refresh-time comparisons
- **AND** refresh cycles remain sequential
