# Sample Application

This is a proof of concept application that demonstrates the integration of:
- ASP.NET Core Web API with Keycloak authentication
- Keycloak for identity and access management
- YARP reverse proxy
- React minimalistic frontend
- Docker Compose setup

New to the token handler? Start with [docs/TOKEN-HANDLER-ONBOARDING.md](docs/TOKEN-HANDLER-ONBOARDING.md).

## Usage in YAPP projects

In Program.CS of your YAPP project, you can add the token handler as follows:

```csharp
  builder.Services.AddTokenHandler(options =>
        {
            var keycloak = builder.Configuration.GetSection("Keycloak");
            options.ConfigureOidcOptions = oidcOptions =>
            {
                oidcOptions.Authority = keycloak["Authority"];
                oidcOptions.ClientId = keycloak["ClientId"];
                oidcOptions.ClientSecret = keycloak["ClientSecret"];
                foreach (var scope in keycloak.GetSection("AdditionalScopes").Get<List<string>>() ?? [])
                {
                    oidcOptions.Scope.Add(scope);
                }
            };
            options.CacheOptions.RedisConnectionString = builder.Configuration["Redis:ConnectionString"] ?? string.Empty;
            // Optional: options.EndpointOptions.RoutePrefix / AuthorizePath / LogoutPath / UserInfoPath
            // Optional: options.PostLogoutRedirectUri = "https://localhost:3000/";  // after logout; default "/"
        });

  var app = builder.Build();

  app.UseRouting();
  app.UseAuthorization();           // after UseRouting, so endpoint authorization metadata is enforced
  app.UseTokenHandler();            // swaps the session cookie for the access token and maps
                                    // /TokenHandler/authorize, /TokenHandler/logout, /TokenHandler/userinfo
```

`UseTokenHandler` maps the login, logout and user info endpoints with minimal APIs; no `AddControllers()` is needed and there is no separate mapping call. Change their route prefix or paths in `AddTokenHandler` through `options.EndpointOptions` (default `/TokenHandler` + `authorize`, `logout`, `userinfo`), e.g. `options.EndpointOptions.RoutePrefix = "/bff"`. Invalid routes (a null prefix, an empty path, two equal paths) and missing Redis or OIDC settings make `UseTokenHandler` throw `InvalidOperationException` at startup. Login and logout always allow anonymous users. `/userinfo` requires a token handler session from the configured session cookie (default `session-id`) and answers 401 without one; an Authorization Bearer value is not a session ID. Hosts can't add their own policies or other conventions to these endpoints. Logout accepts only POST (submit a form from the frontend; a link, GET or `fetch` won't do). It revokes the session's refresh token at Keycloak (best effort: a failure is logged and logout continues), removes the session and its cookie, and redirects to Keycloak's end-session endpoint with the session's stored ID token as `id_token_hint`, so the Keycloak session ends too. The client therefore needs the configured signed-out callback among its *Valid post logout redirect URIs* (`/signout-callback-oidc` by default; Poc.Yarp uses `/gateway/signout-callback-oidc`). Where the browser ends up afterwards is `options.PostLogoutRedirectUri` (a local path or an absolute http(s) URL such as the SPA's origin, default `/`); it never comes from the request. The access token is not revoked: APIs validate it locally and accept it until it expires. Tokens are never stored in the browser: the OIDC scheme runs with `SaveTokens = false`, so `HttpContext.GetTokenAsync(...)` returns `null`; read them from `ITokenStorageService` by session ID.

Call `app.UseAuthorization()` right after `app.UseRouting()` when your host calls `UseRouting()` itself. `WebApplication` adds `UseAuthorization` on its own, but in that case it runs before routing and can't see any endpoint: `/userinfo`'s own session policy then fails every request with "contains authorization metadata, but a middleware was not found", and a fallback policy blocks `/TokenHandler/authorize` despite its `AllowAnonymous`.

`AddTokenHandler` registers authentication and authorization, but no longer MVC or CORS services (it used to call `AddControllers()`). If your host has its own controllers, call `builder.Services.AddControllers()`; if it uses `app.UseCors()`, call `builder.Services.AddCors(...)`.

Authority and client credentials are required. Configure OIDC settings through `TokenHandlerOptions.ConfigureOidcOptions`; the action is applied to the named `"oidc"` options after library defaults, so host values take precedence. The library preserves its session event handlers alongside host event handlers. Missing OIDC values are reported when the named OIDC options are resolved. Redis is required too: set `Redis:ConnectionString` explicitly in configuration; resolving `TokenHandlerOptions` fails if it is absent or whitespace. The refresh window and Redis connection remain on `TokenHandlerOptions`. The session cookie is configured with `options.AuthenticationCookieName` and `options.CookieOptions`; defaults are `session-id`, `HttpOnly = true`, `Secure = true`, and `SameSite = Lax`. These settings control session cookie issuance, request lookup, and logout deletion.

### Token exchange

Token exchange (RFC 8693) is a separate library, `AppForeach.TokenExchange`, independent of the token handler. A BFF that exchanges tokens calls both; an API that calls another API needs only this one:

```csharp
builder.Services.AddTokenExchange(options =>
{
    builder.Configuration.GetSection(TokenExchangeOptions.SectionName).Bind(options); // Enabled, Audiences
    options.Authority = builder.Configuration["Keycloak:Authority"] ?? string.Empty;
    options.ClientId = builder.Configuration["Keycloak:ClientId"] ?? string.Empty;
    options.ClientSecret = builder.Configuration["Keycloak:ClientSecret"] ?? string.Empty;
});

builder.Services.AddHttpClient("InternalApi")
    .AddHttpMessageHandler<TokenExchangeDelegatingHandler>();
```

The client must be allowed to exchange tokens in Keycloak (*Capability config → Standard token exchange*).

A YARP proxy adds `AppForeach.TokenExchange.Yarp`, which exchanges the token for each route's destination before forwarding (still needs `AddTokenExchange` above):

```csharp
builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"))
    .AddTokenExchangeTransform();
```


## Prerequisites

- Docker and Docker Compose
- .NET 10.0 SDK
- Node.js 16

## Setup Instructions (TODO: clean up this section)

1. Start the application:
```bash
docker-compose build
docker-compose up -d
```

2. Access Keycloak at http://localhost:8080
   - Realm "poc" is already created with a client and a user for testing purposes. See the file `.keycloak/realms/poc-realm.json`.
   - If you want to set it up manually, follow these steps:
   	- Create a new realm named "poc"
   	- Create a new client within this realm:
    	 - Client ID: poc-api
    	 - Client Protocol: openid-connect
    	 - Valid Redirect URIs: http://localhost:3000/*
    	 - Web Origins: http://localhost:3000
   	- Create a new user:
    	 - Username: test
    	 - Email: test@example.com
    	 - Password: test123
    	 - Password not temporary
    	 - Email Verified: true
    	- Get the client secret - needed for the API configuration
      - poc-api client
      - Credentials tab
      - Copy the "Client secret"

3. Access the application:
   - Frontend: https://localhost:3000
   - API: http://localhost:5000/api
   - Keycloak: http://localhost:8080
4. Add keycloak host name to the hosts file

127.0.0.1 keycloak #this is needed for internal communication with keycloak within docker compose


5. Shut down the application:
```bash
docker-compose down
docker-compose down -v (to remove volumes)
```

## Development

### Backend
```bash
cd samples\Poc.Api
dotnet run
```
### Yarp
```bash
cd samples\Poc.Yarp
dotnet run
```

YARP is published on host port 5198, and Nginx always proxies to that port. To debug YARP in Visual Studio while the frontend and dependencies run in Compose, stop the Compose YARP container and start the `http` launch profile:

```powershell
docker-compose stop yarp
docker-compose up -d frontend
```

Stop and restart the Visual Studio debug session with the `https` profile so it binds to `0.0.0.0:5198`; an already running process keeps its old binding. Nginx reaches that process through the published host port. To switch back, stop the Visual Studio debug session first, then start the Compose YARP service:

```powershell
docker-compose stop yarp
docker-compose up -d frontend yarp
```

### Frontend
```bash
cd samples\poc-frontend
npm install
npm run dev
```

### Expiring Tokens Refresh Background Worker
```bash
cd src\AppForeach.TokenHandler.BackgroundWorker
dotnet run
```

## Architecture

- Frontend (React + TypeScript) runs on port 3000
- YARP reverse proxy runs on port 5198
- Backend API runs on port 8080 (internal) 
- Keycloak runs on port 8080
- PostgreSQL runs on port 5432 (internal) 


## Sequence Diagram of the Flow

```mermaid

sequenceDiagram
    participant Browser as Frontend #40;React#41;
    participant YARP as BFF/YARP Proxy
    participant TokenHandler as Token Handler Middleware
    participant Cache as Hybrid Cache
    participant Keycloak as Keycloak #40;IdP#41;
    participant API as Backend API

    Note over Browser,API: Initial Authentication Flow
    
    Browser->>YARP: 1. Access protected resource
    YARP->>TokenHandler: 2. Check authentication
    TokenHandler->>Browser: 3. Redirect to /Account/Login
    Browser->>YARP: 4. GET /Account/Login
    YARP->>Keycloak: 5. OIDC Authorization Request
    Keycloak->>Browser: 6. Login page
    Browser->>Keycloak: 7. Submit credentials
    Keycloak->>YARP: 8. Authorization code #40;callback#41;
    
    Note over YARP,Keycloak: Token Exchange
    YARP->>Keycloak: 9. Exchange code for tokens<br/>#40;OnAuthorizationCodeReceived#41;
    Keycloak->>YARP: 10. Access + Refresh tokens
    
    Note over YARP,Cache: Token Storage
    YARP->>Cache: 11. Store tokens with session-id<br/>#40;OnTokenValidated#41;
    YARP->>Browser: 12. Set session-id cookie #40;HttpOnly, Secure#41;
    YARP->>Browser: 13. Redirect to original URL

    Note over Browser,API: Subsequent API Calls

    Browser->>YARP: 14. API request with session-id cookie
    YARP->>TokenHandler: 15. AuthenticationHeaderSubstitutionMiddleware
    TokenHandler->>Cache: 16. Retrieve tokens by session-id
    Cache->>TokenHandler: 17. Return OAuthTokenResponse
    TokenHandler->>TokenHandler: 18. Add Authorization: Bearer {#35;access_token{#35;}
    TokenHandler->>API: 19. Proxied request with Bearer token
    API->>API: 20. Validate JWT token
    API->>TokenHandler: 21. API response
    TokenHandler->>Browser: 22. Response #40;without tokens#41;

    Note over Browser,API: Token Refresh #40;if needed#41;
    
    Browser->>YARP: 23. API request #40;expired token#41;
    TokenHandler->>Cache: 24. Get tokens
    TokenHandler->>Keycloak: 25. Refresh token request
    Keycloak->>TokenHandler: 26. New access token
    TokenHandler->>Cache: 27. Update cached tokens
    TokenHandler->>API: 28. Retry with new token

```
