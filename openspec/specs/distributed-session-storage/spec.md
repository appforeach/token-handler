# distributed-session-storage Specification

## Purpose

Defines shared session storage, synchronized session index updates, and the visibility of completed session operations across BFF instances and refresh workers using the same Redis store.

## Requirements

### Requirement: Session storage is shared
The default token handler storage MUST persist token responses, protected ticket bytes and the session index in the configured shared Redis cache. BFF instances and refresh workers MUST resolve session data from that shared store without depending on application instance affinity or local token caching.

#### Scenario: Another node accepts an existing session
- **GIVEN** two BFF instances share Redis and compatible Data Protection settings
- **WHEN** a user signs in on the first instance and sends their session cookie to the second instance
- **THEN** the second instance resolves the same ticket and token response and substitutes the access token on a proxied request

#### Scenario: Completed refresh is visible on the other node
- **GIVEN** two instances have previously read the same session
- **WHEN** one instance successfully stores a refreshed token response
- **THEN** a subsequent read on the other instance returns that response

#### Scenario: Completed ticket renewal is visible on the other node
- **GIVEN** two instances have previously read the same protected ticket
- **WHEN** one instance successfully renews the ticket
- **THEN** a subsequent read on the other instance restores the renewed ticket under the same session ID

#### Scenario: Worker resolves a session created by a BFF
- **WHEN** a BFF successfully creates and indexes a token session
- **THEN** the refresh infrastructure in another process can enumerate the session ID and retrieve its token response

### Requirement: Cache operations and locking use the common cache contract
The library MUST retain `ICacheService` as the common contract for typed cache operations, byte-oriented cache operations and scoped distributed locking. The default implementation MUST use the configured shared cache and lock provider. Token and ticket storage MUST use this contract for cache access and any locking they require.

#### Scenario: Typed and byte-oriented values share the cache backend
- **WHEN** a caller stores a typed value or raw bytes through the default cache service
- **THEN** the entry is persisted in the configured shared cache and retrieved using the corresponding operation

#### Scenario: A caller executes an operation under a shared lock
- **WHEN** a caller requests a scoped lock for a cache key through the cache service
- **THEN** the operation executes only after the distributed lock is acquired and the lock is released when the operation completes or throws

### Requirement: Shared storage preserves session lifetimes
Token responses MUST retain their access-token remaining lifetime plus the five-minute refresh retry window, using a positive token response lifetime when JWT expiration is unavailable and five minutes when neither is available. Tickets MUST retain their supplied expiration independently. Successful refresh and ticket renewal MUST update their respective lifetimes.

#### Scenario: Access token reaches expiry before its retry window ends
- **WHEN** an access token reaches its expiration while its refresh retry window is still active
- **THEN** the token response remains retrievable for refresh until the retention period ends

#### Scenario: A token response expires
- **WHEN** the token response retention period ends without successful refresh
- **THEN** subsequent reads on all instances return no token response

#### Scenario: A ticket expires
- **WHEN** a protected ticket reaches its supplied expiration
- **THEN** subsequent reads on all instances return no ticket, even if its token response remains available

### Requirement: Session index mutations are synchronized across instances
All default token storage instances sharing a session index MUST acquire the same Redis-backed distributed lock before modifying it. Index additions and removals MUST read the current index and store the updated index while holding valid lock ownership. Lock acquisition MUST support a bounded timeout and cancellation.

#### Scenario: Concurrent sessions are added on different nodes
- **GIVEN** two BFF instances share the Redis session index and lock provider
- **WHEN** both instances successfully store different sessions concurrently
- **THEN** both session IDs are present in the index

#### Scenario: Addition and removal occur concurrently
- **WHEN** one instance adds a session while another instance removes a different session
- **THEN** after both operations complete the added session is indexed and the removed session is absent

#### Scenario: Lock acquisition is unsuccessful
- **WHEN** a caller times out waiting for the session index lock or the acquisition is cancelled
- **THEN** the caller does not modify the index and the operation fails

#### Scenario: Index update throws while holding the lock
- **WHEN** an index read or write fails while a node holds the lock
- **THEN** the operation fails and the lock handle is disposed so another node can acquire the lock

#### Scenario: Lock holder stops responding
- **WHEN** an instance stops renewing an acquired lock after its process terminates
- **THEN** the lock eventually expires and another instance can acquire it

#### Scenario: Active holder detects lock ownership loss
- **WHEN** a node detects loss of lock ownership before completing an index mutation
- **THEN** it stops the mutation and does not report a successful index update

### Requirement: Completed session removal is visible across instances
After successful session removal, the shared token response, ticket and session index entry MUST be absent from subsequent reads on other instances, provided there is no intervening session write.

#### Scenario: Logout on one node
- **GIVEN** two BFF instances have previously accepted the same session cookie
- **WHEN** the user completes local logout on one instance
- **THEN** subsequent requests carrying that cookie on either instance cannot obtain a token handler session

### Requirement: Shared storage failures propagate
The default session storage MUST report failed shared cache operations to its callers and MUST NOT provide stale locally cached session data when Redis is unavailable.

#### Scenario: Redis is unavailable during token lookup
- **WHEN** a BFF cannot read a session's current token response from Redis
- **THEN** the request cannot be forwarded using a previously cached token response

#### Scenario: Redis is unavailable during token persistence
- **WHEN** a required shared storage write fails
- **THEN** the operation cannot report the session as successfully stored or refreshed
