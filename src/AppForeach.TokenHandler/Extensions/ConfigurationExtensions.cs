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
using System.Reflection;

namespace AppForeach.TokenHandler.Extensions;

public static class ConfigurationExtensions
{
    public static string AuthenticationCookieName = "session-id";

    /// <summary>
    /// Name of the <see cref="HttpClient"/> the token handler uses to call the token endpoint (refresh).
    /// </summary>
    public const string TokenHandlerHttpClientName = "TokenHandler";

    public static IServiceCollection AddExpiringTokensRefreshInfrastructure(this IServiceCollection services, Action<TokenHandlerOptions> configureOptions)
    {
        var tokenHandlerOptions = TokenHandlerOptions.Default;
        ArgumentNullException.ThrowIfNull(configureOptions);
        configureOptions(tokenHandlerOptions);
        tokenHandlerOptions.ValidateRequiredOidcOptions();

        services.Configure<TokenHandlerOptions>(options =>
        {
            options.OidcOptions = tokenHandlerOptions.OidcOptions;
            options.RefreshBeforeExpirationInMinutes = tokenHandlerOptions.RefreshBeforeExpirationInMinutes;
            options.RedisConnectionString = tokenHandlerOptions.RedisConnectionString;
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

    public static IServiceCollection AddTokenHandler(this IServiceCollection services, Action<TokenHandlerOptions> configureOptions)
    {
        var tokenHandlerOptions = TokenHandlerOptions.Default;
        ArgumentNullException.ThrowIfNull(configureOptions);
        configureOptions(tokenHandlerOptions);
        tokenHandlerOptions.ValidateRequiredOidcOptions();

        services.AddExpiringTokensRefreshInfrastructure(options =>
        {
            options.OidcOptions = tokenHandlerOptions.OidcOptions;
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
           CopyOpenIdConnectOptions(tokenHandlerOptions.OidcOptions, options);
           options.ResponseType = OpenIdConnectResponseType.Code;

           options.SaveTokens = true;
           options.GetClaimsFromUserInfoEndpoint = true;

           // Map claims if needed
           if (!options.Scope.Contains("openid"))
           {
               options.Scope.Add("openid");
           }

           if (!options.Scope.Contains("profile"))
           {
               options.Scope.Add("profile");
           }

           options.TokenValidationParameters ??= new TokenValidationParameters();
           options.TokenValidationParameters.NameClaimType = "preferred_username";
           options.TokenValidationParameters.RoleClaimType = "roles";

           var configuredEvents = options.Events ?? new OpenIdConnectEvents();
           var configuredOnAuthorizationCodeReceived = configuredEvents.OnAuthorizationCodeReceived;
           var configuredOnTokenValidated = configuredEvents.OnTokenValidated;
           var configuredOnAuthenticationFailed = configuredEvents.OnAuthenticationFailed;
           options.Events = configuredEvents;
           options.Events.OnAuthorizationCodeReceived = async context =>
           {
               Debug.WriteLine($"Received auth code: {context.ProtocolMessage.Code}");
               if (configuredOnAuthorizationCodeReceived is not null)
               {
                   await configuredOnAuthorizationCodeReceived(context);
               }
           };
           options.Events.OnTokenValidated = async context =>
           {
               Debug.WriteLine($"Authenticated user: {context.Principal?.Identity?.Name}");

               if (context.TokenEndpointResponse is not null)
               {
                   var tokensStorage = context.HttpContext.RequestServices.GetRequiredService<ITokenStorageService>();
                   var sessionId = Guid.NewGuid().ToString();
                   await tokensStorage.StoreAsync(sessionId, context.TokenEndpointResponse);

                   context.HttpContext.Response.Cookies.Append(AuthenticationCookieName, sessionId, new CookieOptions
                   {
                       HttpOnly = true,
                       Secure = true
                   });

                   if (context.Properties is not null)
                   {
                       context.Properties.RedirectUri = context.ProtocolMessage.RedirectUri ?? "http://localhost:3000";
                   }
               }

               if (configuredOnTokenValidated is not null)
               {
                   await configuredOnTokenValidated(context);
               }
           };
           options.Events.OnAuthenticationFailed = async context =>
           {
               Debug.WriteLine("Authentication failed: " + context.Exception.Message);
               if (configuredOnAuthenticationFailed is not null)
               {
                   await configuredOnAuthenticationFailed(context);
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

    private static void CopyOpenIdConnectOptions(OpenIdConnectOptions source, OpenIdConnectOptions destination)
    {
        foreach (var property in typeof(OpenIdConnectOptions).GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (property.GetIndexParameters().Length != 0 || property.GetMethod?.IsPublic != true)
            {
                continue;
            }

            var sourceValue = property.GetValue(source);
            if (sourceValue is IEnumerable<string> sourceValues
                && property.GetValue(destination) is ICollection<string> destinationValues)
            {
                var values = sourceValues.ToArray();
                destinationValues.Clear();
                foreach (var value in values)
                {
                    destinationValues.Add(value);
                }
            }
            else if (property.SetMethod?.IsPublic == true)
            {
                property.SetValue(destination, sourceValue);
            }
        }
    }

    public static IApplicationBuilder UseTokenHandler(this IApplicationBuilder app)
    {
        app.UseMiddleware<AuthenticationHeaderSubstitutionMiddleware>();
        return app;
    }
}
