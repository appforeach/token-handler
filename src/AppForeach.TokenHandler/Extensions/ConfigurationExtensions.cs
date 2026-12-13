using AppForeach.TokenHandler.Middleware;
using AppForeach.TokenHandler.Services;
using AppForeach.TokenHandler.Services.Expiring_Sessions_Refresh;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using System.Diagnostics;

namespace AppForeach.TokenHandler.Extensions;

public static class ConfigurationExtensions
{
    public static string AuthenticationCookieName = "session-id";

    /// <summary>
    /// Name of the <see cref="HttpClient"/> the token handler uses to call the token endpoint (refresh).
    /// </summary>
    public const string TokenHandlerHttpClientName = "TokenHandler";

    public static IServiceCollection AddExpiringTokensRefreshInfrastructure(this IServiceCollection services, Action<TokenHandlerOptions>? overrideOptions)
    {
        var tokenHandlerOptions = TokenHandlerOptions.Default;

        overrideOptions?.Invoke(tokenHandlerOptions);

        services.Configure<TokenHandlerOptions>(options =>
        {
            options.Authority = tokenHandlerOptions.Authority;
            options.ClientId = tokenHandlerOptions.ClientId;
            options.ClientSecret = tokenHandlerOptions.ClientSecret;
            options.Realm = tokenHandlerOptions.Realm;
            options.RefreshBeforeExpirationInMinutes = tokenHandlerOptions.RefreshBeforeExpirationInMinutes;
        });

        services.AddMemoryCache();

        //services.AddDistributedMemoryCache(); // For development/testing, replace with Redis in production

        // Configure Redis as distributed cache
        services.AddStackExchangeRedisCache(options =>
        {
            options.Configuration = tokenHandlerOptions.RedisConnectionString ?? "localhost:6379";
            options.InstanceName = "TokenHandler_";
        });

        services.AddHybridCache();
        services.AddHttpClient(TokenHandlerHttpClientName);
        services.TryAddSingleton<ITokenStorageService, TokenStorageService>();
        services.TryAddSingleton<ITokenRefreshService, TokenRefreshService>();
        services.TryAddSingleton<IExpiringTokensRefreshService, ExpiringTokensRefreshService>();

        return services;
    }

    public static IServiceCollection AddTokenHandler(this IServiceCollection services, Action<TokenHandlerOptions>? overrideOptions)
    {
        var tokenHandlerOptions = TokenHandlerOptions.Default;
        overrideOptions?.Invoke(tokenHandlerOptions);

        services.AddExpiringTokensRefreshInfrastructure(options =>
        {
            options.Authority = tokenHandlerOptions.Authority;
            options.ClientId = tokenHandlerOptions.ClientId;
            options.ClientSecret = tokenHandlerOptions.ClientSecret;
            options.Realm = tokenHandlerOptions.Realm;
            options.RefreshBeforeExpirationInMinutes = tokenHandlerOptions.RefreshBeforeExpirationInMinutes;
            options.RedisConnectionString = tokenHandlerOptions.RedisConnectionString;
        });

        services.AddHttpContextAccessor();

        services.AddAuthentication(options =>
        {
            options.DefaultScheme = "Cookies";
            options.DefaultChallengeScheme = "oidc";
        })
        .AddCookie(options =>
        {
            options.LoginPath = "/Account/Login/";
        })
       .AddOpenIdConnect("oidc", options =>
       {
           options.Authority = tokenHandlerOptions.Authority;
           options.ClientId = tokenHandlerOptions.ClientId;
           options.ClientSecret = tokenHandlerOptions.ClientSecret;
           options.ResponseType = OpenIdConnectResponseType.Code;

           options.SaveTokens = true;
           options.GetClaimsFromUserInfoEndpoint = true;

           //dev config only
           options.RequireHttpsMetadata = false;

           options.CallbackPath = "/signin-oidc"; // Default

           // Map claims if needed
           options.Scope.Add("openid");
           options.Scope.Add("profile");

           foreach (var scope in tokenHandlerOptions.AdditionalScopes)
           {
               options.Scope.Add(scope);
           }

           options.TokenValidationParameters = new TokenValidationParameters
           {
               NameClaimType = "preferred_username",
               RoleClaimType = "roles"
           };
           options.Events = new OpenIdConnectEvents
           {
               OnAuthorizationCodeReceived = async context =>
               {
                   // Your custom logic here before the token is redeemed
                   var code = context.ProtocolMessage.Code;
                   var redirectUri = context.ProtocolMessage.RedirectUri;

                   Debug.WriteLine($"Received auth code: {code}");

                   // You can call an external service or modify the token request

                   await Task.CompletedTask;
               },
               OnTokenValidated = async context =>
               {
                   var tokensStorage = context.HttpContext.RequestServices.GetRequiredService<ITokenStorageService>();
                   Debug.WriteLine($"Authenticated user: {context.Principal?.Identity?.Name}");

                   if (context.TokenEndpointResponse is null)
                       return;

                   var sessionId = Guid.NewGuid().ToString();
                   await tokensStorage.StoreAsync(sessionId, context.TokenEndpointResponse);

                   var httpContext = context.HttpContext;
                   httpContext.Response.Cookies.Append(AuthenticationCookieName, sessionId, new CookieOptions
                   {
                       HttpOnly = true,
                       Secure = true,
                       // SameSite = SameSiteMode.Strict,
                       // Expires = DateTimeOffset.UtcNow.AddHours(1)
                   });

                   if (context.Properties is not null)
                   {
                       context.Properties.RedirectUri = context.ProtocolMessage.RedirectUri ?? "http://localhost:3000";
                   }

                   await Task.CompletedTask;
               },
               OnAuthenticationFailed = context =>
               {
                   Debug.WriteLine("Authentication failed: " + context.Exception.Message);
                   return Task.CompletedTask;
               }
           };
       })
       // Authenticates by the token handler session itself (401 when there is none); /userinfo requires it.
       .AddScheme<AuthenticationSchemeOptions, TokenHandlerSessionAuthenticationHandler>(
           TokenHandlerSessionDefaults.AuthenticationScheme, configureOptions: null);

        // Authorization used to arrive as a side effect of AddControllers(); keep registering it. The endpoints'
        // AllowAnonymous and a host's RequireAuthorization are enforced only if UseAuthorization runs after UseRouting:
        // a host that calls UseRouting() itself must also call UseAuthorization() after it, because the one
        // WebApplication adds on its own would run before routing.
        services.AddAuthorization();

        // The endpoints (/TokenHandler/authorize, /logout, ...) are mapped by the host with MapTokenHandlerEndpoints.
        // No MVC or CORS services are registered: a host with its own controllers calls AddControllers(),
        // and one that uses UseCors() calls AddCors().
        return services;
    }

    public static IApplicationBuilder UseTokenHandler(this IApplicationBuilder app)
    {
        app.UseMiddleware<AuthenticationHeaderSubstitutionMiddleware>();
        return app;
    }
}
