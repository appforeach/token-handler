using AppForeach.TokenExchange.Options;
using AppForeach.TokenHandler.Options;
using AppForeach.TokenExchange.Extensions;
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
            options.OidcOptions.Authority = builder.Configuration.GetValue<string>("Keycloak:Authority");
            options.OidcOptions.ClientId = builder.Configuration.GetValue<string>("Keycloak:ClientId");
            options.OidcOptions.ClientSecret = builder.Configuration.GetValue<string>("Keycloak:ClientSecret");
            // The local sample Keycloak endpoint uses HTTP. Keep HTTPS metadata enforcement in every other environment.
            options.OidcOptions.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
            options.OidcOptions.CallbackPath = "/gateway/signin-oidc";
            options.OidcOptions.SignedOutCallbackPath = "/gateway/signout-callback-oidc";
            foreach (var scope in builder.Configuration.GetSection("Keycloak:AdditionalScopes").Get<List<string>>() ?? [])
            {
                options.OidcOptions.Scope.Add(scope);
            }
            options.CacheOptions.RedisConnectionString = builder.Configuration.GetValue<string>("Redis:ConnectionString") ?? string.Empty;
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

        app.UseTokenHandler();

        // /TokenHandler/authorize, /logout, /userinfo; their fixed segments win over the proxy's catch-all route.
        app.MapTokenHandlerEndpoints(c =>
        {
            c.AuthorizePath = "/authorize";
        });

        app.MapReverseProxy();

        app.Run();
    }
}
