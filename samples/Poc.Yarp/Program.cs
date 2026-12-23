using AppForeach.TokenHandler.Configuration;
using AppForeach.TokenHandler.Tokens.Options;
using AppForeach.TokenHandler.Tokens.Refresh.Options;
using Poc.TimeMachine;

internal class Program
{
    private static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        var timeMachineEnabled = builder.Configuration.GetValue<bool>("TimeMachine:Enabled");
        if (timeMachineEnabled)
            builder.Services.AddTimeMachine();

        // Add services to the container.
        // Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
        builder.Services.AddOpenApi();
        builder.Services.AddHttpClient();
        builder.Services.AddReverseProxy()
            .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));
        builder.Services.AddSession();

        var tokenHandlerSection = builder.Configuration.GetSection("TokenHandler");
        var allowedRedirectUrls = tokenHandlerSection.GetSection("AllowedRedirectUrls").Get<List<string>>() ?? [];
        var allowedOidcParameters = tokenHandlerSection.GetSection("AllowedOidcParameters").Get<List<string>>() ?? [];
        var accessTokenOptions = tokenHandlerSection.GetSection("AccessTokenOptions").Get<AccessTokenOptions>() ?? new();
        var refreshTokenOptions = tokenHandlerSection.GetSection("RefreshTokenOptions").Get<RefreshTokenOptions>() ?? new();

        var backgroundRefreshOptions = builder.Configuration.GetSection("ExpiringTokensRefreshWorker").Get<BackgroundRefreshOptions>() ?? new();

        var keycloakOptions = builder.Configuration.GetSection("Keycloak").Get<KeycloakOptions>() ?? new();
        var requireHttpsMetadata = !builder.Environment.IsDevelopment();

        var redisConnectionString = builder.Configuration.GetValue<string>("Redis:ConnectionString") ?? string.Empty;
        var postLogoutRedirectUri = builder.Configuration.GetValue<string>("FrontEnd:RedirectAfterLogout") ?? "/";

        builder.Services.AddTokenHandler(options =>
        {
            options.AllowedRedirectUrls = allowedRedirectUrls;
            options.AllowedOidcParameters = allowedOidcParameters;
            options.AccessTokenOptions = accessTokenOptions;
            options.RefreshTokenOptions = refreshTokenOptions;

            options.ConfigureOidcOptions = oidcOptions =>
            {
                oidcOptions.Authority = keycloakOptions.Authority;
                oidcOptions.ClientId = keycloakOptions.ClientId;
                oidcOptions.ClientSecret = keycloakOptions.ClientSecret;
                oidcOptions.RequireHttpsMetadata = requireHttpsMetadata;
                oidcOptions.CallbackPath = "/gateway/signin-oidc";
                oidcOptions.SignedOutCallbackPath = "/gateway/signout-callback-oidc";
                oidcOptions.MapInboundClaims = false;
                oidcOptions.TokenValidationParameters.NameClaimType = "preferred_username";
                oidcOptions.TokenValidationParameters.RoleClaimType = "roles";
                foreach (var scope in keycloakOptions.AdditionalScopes ?? [])
                {
                    oidcOptions.Scope.Add(scope);
                }
            };
            options.CacheOptions.RedisConnectionString = redisConnectionString;
            options.EndpointOptions.LoginPath = "/login";
            // After logout the browser returns to the SPA, not to / on the BFF (which YARP would forward to the API).
            options.PostLogoutRedirectUri = postLogoutRedirectUri;
        });

        builder.Services.AddExpiringTokensRefreshWorker(options =>
        {
            options.BackgroundRefreshOptions.Enabled = backgroundRefreshOptions.Enabled;
            options.BackgroundRefreshOptions.PollingIntervalInMinutes = backgroundRefreshOptions.PollingIntervalInMinutes;
            options.AccessTokenOptions = accessTokenOptions;
            options.RefreshTokenOptions = refreshTokenOptions;
            options.CacheOptions.RedisConnectionString = redisConnectionString;

            options.ConfigureOidcOptions = oidcOptions =>
            {
                oidcOptions.Authority = keycloakOptions.Authority;
                oidcOptions.ClientId = keycloakOptions.ClientId;
                oidcOptions.ClientSecret = keycloakOptions.ClientSecret;
            };
        });

        builder.Services.AddCors(options =>
        {
            options.AddDefaultPolicy(
                policy =>
                {
                    if (builder.Environment.IsDevelopment())
                    {
                        policy
                            .SetIsOriginAllowed(_ => true) // Allow any origin in development
                            .AllowAnyHeader()
                            .AllowAnyMethod()
                            .AllowCredentials();
                    }
                });
        });

        var app = builder.Build();

        // Configure the HTTP request pipeline.
        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
            app.UseDeveloperExceptionPage();
        }

        app.UseCors();
        app.UseSession();

        app.UseHttpsRedirection();
        app.UseRouting();

        // After UseRouting, so endpoint metadata (the token handler's AllowAnonymous, RequireAuthorization) is enforced.
        // Because this app calls UseRouting itself, the UseAuthorization WebApplication would add on its own runs before
        // routing and can't see any endpoint.
        app.UseAuthorization();

        // Swaps the session cookie for the access token and maps /TokenHandler/login, /logout, /userinfo;
        // their fixed segments win over the proxy's catch-all route.
        app.UseTokenHandler();

        if (timeMachineEnabled)
            app.MapTimeMachineEndpoints();

        app.MapReverseProxy();

        app.Run();
    }
}
