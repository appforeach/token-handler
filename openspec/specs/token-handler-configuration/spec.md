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
The BFF registration entry point MUST validate that OIDC authority, client ID, and client secret are present and report missing values during configuration.

#### Scenario: Required OIDC setting is missing
- **WHEN** BFF registration is configured with one or more missing required OIDC settings
- **THEN** registration fails with an exception identifying each missing setting

#### Scenario: Required OIDC settings are present
- **WHEN** BFF registration is configured with authority, client ID, and client secret
- **THEN** registration completes without requiring a separate validation call
