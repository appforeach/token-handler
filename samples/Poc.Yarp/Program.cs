using AppForeach.TokenExchange.Extensions;
using AppForeach.TokenExchange.Options;
using AppForeach.TokenExchange.Yarp.Extensions;
using AppForeach.TokenHandler.Extensions;

internal class Program
{
    private static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        // Add services to the container.
        // Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
        builder.Services.AddOpenApi();
        builder.Services.AddHttpClient();
        builder.Services.AddReverseProxy()
            .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"))
            .AddTokenExchangeTransform();
        builder.Services.AddSession();

        builder.Services.AddTokenHandler(options =>
        {
            options.AllowedRedirectUrls = builder.Configuration.GetSection("TokenHandler:AllowedRedirectUrls").Get<List<string>>() ?? [];
            options.AllowedOidcParameters = builder.Configuration.GetSection("TokenHandler:AllowedOidcParameters").Get<List<string>>() ?? [];
            options.BackgroundRefreshOptions.Enabled = true;
            builder.Configuration.GetSection("TokenHandler:BackgroundRefreshOptions").Bind(options.BackgroundRefreshOptions);
            builder.Configuration.GetSection("TokenHandler:AccessTokenOptions").Bind(options.AccessTokenOptions);
            options.ConfigureOidcOptions = oidcOptions =>
            {
                oidcOptions.Authority = builder.Configuration.GetValue<string>("Keycloak:Authority");
                oidcOptions.ClientId = builder.Configuration.GetValue<string>("Keycloak:ClientId");
                oidcOptions.ClientSecret = builder.Configuration.GetValue<string>("Keycloak:ClientSecret");                
                //TODO: migreate in docker to https idp and remove this, make this as required to be true in validations
                oidcOptions.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
                oidcOptions.CallbackPath = "/gateway/signin-oidc";
                oidcOptions.SignedOutCallbackPath = "/gateway/signout-callback-oidc";
                oidcOptions.MapInboundClaims = false;
                oidcOptions.TokenValidationParameters.NameClaimType = "preferred_username";
                oidcOptions.TokenValidationParameters.RoleClaimType = "roles";
                foreach (var scope in builder.Configuration.GetSection("Keycloak:AdditionalScopes").Get<List<string>>() ?? [])
                {
                    oidcOptions.Scope.Add(scope);
                }
            };
            options.CacheOptions.RedisConnectionString = builder.Configuration.GetValue<string>("Redis:ConnectionString") ?? string.Empty;
            options.EndpointOptions.LoginPath = "/login";
            // After logout the browser returns to the SPA, not to / on the BFF (which YARP would forward to the API).
            options.PostLogoutRedirectUri = builder.Configuration.GetValue<string>("FrontEnd:RedirectAfterLogout") ?? "/";
        });

        // Exchanges the session's access token for the proxy destination's audience, as the Keycloak client "bff".
        builder.Services.AddTokenExchange(options =>
        {
            builder.Configuration.GetSection(TokenExchangeOptions.SectionName).Bind(options);
            options.Authority = builder.Configuration["Keycloak:Authority"]
                ?? throw new InvalidOperationException("Configuration 'Keycloak:Authority' is required.");
            options.ClientId = builder.Configuration["Keycloak:ClientId"]
                ?? throw new InvalidOperationException("Configuration 'Keycloak:ClientId' is required.");
            options.ClientSecret = builder.Configuration["Keycloak:ClientSecret"]
                ?? throw new InvalidOperationException("Configuration 'Keycloak:ClientSecret' is required.");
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

        app.MapReverseProxy();

        app.Run();
    }
}
