using AppForeach.TokenExchange.Extensions;
using AppForeach.TokenExchange.Yarp.Extensions;
using AppForeach.TokenHandler.Extensions;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;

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
            options.Authority = builder.Configuration.GetValue<string>("Keycloak:Authority");
            options.ClientId = builder.Configuration.GetValue<string>("Keycloak:ClientId");
            options.ClientSecret = builder.Configuration.GetValue<string>("Keycloak:ClientSecret");
            options.Realm = builder.Configuration.GetValue<string>("Keycloak:Realm");
            options.RedisConnectionString = builder.Configuration.GetValue<string>("Redis:ConnectionString") ?? TokenHandlerOptions.Default.RedisConnectionString;
            options.AdditionalScopes = builder.Configuration.GetSection("Keycloak:AdditionalScopes").Get<List<string>>() ?? [];
        });

        builder.Services.PostConfigure<OpenIdConnectOptions>("oidc", options =>
        {
            options.CallbackPath = "/gateway/signin-oidc";
            options.SignedOutCallbackPath = "/gateway/signout-callback-oidc";
        });

        // Exchanges the session's access token for the proxy destination's audience, as the Keycloak client "bff".
        builder.Services.AddTokenExchange(options =>
        {
            builder.Configuration.GetSection(TokenExchangeOptions.SectionName).Bind(options);
            options.Authority = builder.Configuration["Keycloak:Authority"] ?? string.Empty;
            options.ClientId = builder.Configuration["Keycloak:ClientId"] ?? string.Empty;
            options.ClientSecret = builder.Configuration["Keycloak:ClientSecret"] ?? string.Empty;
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
