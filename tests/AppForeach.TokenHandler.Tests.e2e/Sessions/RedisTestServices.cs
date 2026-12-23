using AppForeach.TokenHandler.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace AppForeach.TokenHandler.Tests.e2e.Sessions;

internal static class RedisTestServices
{
    public static ServiceProvider Create(int database)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddExpiringTokensRefreshInfrastructure(options =>
        {
            options.CacheOptions.RedisConnectionString =
                $"localhost:6379,defaultDatabase={database},connectTimeout=3000,syncTimeout=3000,asyncTimeout=3000,connectRetry=0";
            options.ConfigureOidcOptions = oidc =>
            {
                oidc.Authority = "http://localhost:8080/realms/poc";
                oidc.ClientId = "bff";
                oidc.ClientSecret = "your-client-secret-here";
            };
        });
        return services.BuildServiceProvider();
    }

    public static IDatabase GetDatabase(this IServiceProvider provider) =>
        provider.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
}
