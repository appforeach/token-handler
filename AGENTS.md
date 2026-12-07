# AGENTS.md

## Project Overview

**AppForeach.TokenHandler** is a .NET 9.0 library implementing token exchange and refresh patterns for Keycloak-based OpenID Connect authentication. It provides middleware and services for:

- Token exchange and refresh flows (RFC 8693)
- Hybrid token caching (memory + Redis)
- Background token refresh for expiring tokens
- BFF (Backend for Frontend) authentication patterns

The repository contains:
- **src/AppForeach.TokenHandler** — Core library (NuGet package)
- **src/AppForeach.TokenHandler.BackgroundWorker** — Background service for automatic token refresh
- **samples/** — Reference implementations (YARP proxy, Web API, React frontend, background worker)
- **tests/** — Unit tests for core library and background worker

## Build & Development Commands

### Building
```bash
# Restore and build solution
dotnet build

# Build specific project
dotnet build src/AppForeach.TokenHandler/AppForeach.TokenHandler.csproj
```

### Running Tests
```bash
# Run all tests
dotnet test

# Run tests for TokenHandler library
dotnet test tests/AppForeach.TokenHandler.Tests/AppForeach.TokenHandler.Tests.csproj

# Run tests for BackgroundWorker
dotnet test tests/AppForeach.TokenHandler.BackgroundWorker.Tests/AppForeach.TokenHandler.BackgroundWorker.Tests.csproj

# Run with coverage
dotnet test /p:CollectCoverage=true
```

### Running Samples

**YARP Reverse Proxy (BFF pattern):**
```bash
cd samples/Poc.Yarp
dotnet run  # Runs on port 5198
```

**Backend API:**
```bash
cd samples/Poc.Api
dotnet run  # Runs on port 8080 (internal)
```

**Background Worker:**
```bash
cd samples/Poc.BackgroundWorker
dotnet run
# or
cd src/AppForeach.TokenHandler.BackgroundWorker
dotnet run
```

**Frontend (React + TypeScript):**
```bash
cd samples/poc-frontend
npm install
npm run dev  # Runs on port 3000
```

### Docker Setup
```bash
# Build and start all services (Keycloak, PostgreSQL, etc.)
docker-compose build
docker-compose up -d

# Stop all services
docker-compose down

# Stop and remove volumes
docker-compose down -v

# Add Keycloak to hosts file (required for Docker networking):
# 127.0.0.1 keycloak
```

Default credentials in .keycloak/realms/poc-realm.json:
- User: `test` / Password: `test123`
- Keycloak: http://localhost:8080

## Architecture

### Core Components

**AuthenticationHeaderSubstitutionMiddleware** (`src/AppForeach.TokenHandler/Middleware/`)
- Intercepts HTTP requests and injects OAuth bearer tokens from cache
- Handles token refresh if token is near expiration
- Bridges browser session cookies (session-id) to backend OAuth tokens

**Token Services** (`src/AppForeach.TokenHandler/Services/`)
- **ITokenStorageService** — Hybrid cache (memory + Redis) for OAuth tokens, keyed by session ID
- **ITokenRefreshService** — Checks if token needs refresh; calls Keycloak refresh endpoint
- **ITokenExchangeService** — Token exchange flow (RFC 8693) implementation
- **IExpiringTokensRefreshService** — Background service for proactive token refresh

**Configuration** (`src/AppForeach.TokenHandler/Extensions/ConfigurationExtensions.cs`)
- `AddTokenHandler()` — Registers full pipeline: auth + middleware + cache
- `AddExpiringTokensRefreshInfrastructure()` — Configures cache and background worker
- Requires Keycloak Authority, ClientId, ClientSecret, Realm, optional RedisConnectionString

### Data Flow

1. **Initial Authentication**: Browser → YARP → Keycloak (OIDC login) → Session stored + bearer token cached
2. **Subsequent Requests**: Browser (session-id cookie) → Middleware retrieves token from cache → Injects Bearer header → Backend API
3. **Token Refresh**: If token near expiration, middleware exchanges refresh token for new access token before proxying request
4. **Proactive Refresh** (Background Worker): Periodically refreshes tokens before expiration (default 1 minute before expiry)

### Caching Strategy

- **Memory cache** (HybridCache) for fast in-process token lookup
- **Redis** (optional, configured via RedisConnectionString) for distributed scenarios
- Fallback to memory-only if Redis unavailable
- Session tokens keyed as: `session-id` → `OAuthTokenResponse` (access token, refresh token, expiry)

## Key Files & Patterns

| File | Purpose |
|------|---------|
| `ConfigurationExtensions.cs` | Extension methods for DI setup; defines auth flow events |
| `AuthenticationHeaderSubstitutionMiddleware.cs` | Token injection and refresh; core middleware |
| `TokenStorageService.cs` | HybridCache wrapper for session token storage |
| `TokenRefreshService.cs` | Decides if refresh needed; calls Keycloak token endpoint |
| `ExpiringTokensRefreshService.cs` | Background worker that proactively refreshes expiring tokens |
| `.keycloak/realms/poc-realm.json` | Keycloak realm configuration (users, clients, scopes) |

## Development Notes

### Adding Token Handler to a New Project

```csharp
// Program.cs
builder.Services.AddTokenHandler(options =>
{
    options.Authority = builder.Configuration["Keycloak:Authority"];
    options.ClientId = builder.Configuration["Keycloak:ClientId"];
    options.ClientSecret = builder.Configuration["Keycloak:ClientSecret"];
    options.Realm = builder.Configuration["Keycloak:Realm"];
});

var app = builder.Build();
app.UseTokenHandler();  // Register middleware
```

### Testing Token Flows

- Tests in `tests/AppForeach.TokenHandler.Tests/` mock `ITokenStorageService`, `ITokenRefreshService`, and HTTP calls
- Use `Moq` for service mocking
- Background worker tests in `AppForeach.TokenHandler.BackgroundWorker.Tests/`

### Keycloak Configuration

- Realm: `poc` (see `.keycloak/realms/poc-realm.json`)
- Client: `poc-api` (OpenID Connect type)
- Scopes: `openid`, `profile`
- Token endpoint: `{Authority}/protocol/openid-connect/token`
- Refresh endpoint: Same as token endpoint with `grant_type=refresh_token`

### Redis Integration

- Enabled by default in `ConfigurationExtensions.cs`
- Configure via `TokenHandlerOptions.RedisConnectionString` (default: `localhost:6379`)
- Falls back to memory-only cache if Redis unavailable
- For development without Redis, comment out Redis configuration and use memory cache only

### Naming Conventions

- Cookie name for session ID: `"session-id"` (defined in `ConfigurationExtensions.AuthenticationCookieName`)
- Bearer token header: `"Authorization"`
- HttpClient name: `"TokenExchange"`

## Troubleshooting

**"Invalid redirect_uri"** — Ensure YARP redirect URI matches Keycloak client configuration
**Token refresh fails** — Check Keycloak client has "Direct Access Grants Enabled" and client credentials are correct
**Redis connection errors** — Verify Redis is running (or disable Redis and use memory cache)
**Tests fail with "object reference not set"** — Ensure mocks are set up for token storage and refresh services

## References

- Keycloak OpenID Connect: http://localhost:8080/realms/poc/.well-known/openid-configuration
- RFC 8693 (Token Exchange): https://tools.ietf.org/html/rfc8693
- YARP Proxy docs: https://microsoft.github.io/reverse-proxy/
- README.md: Sequence diagrams and usage examples
