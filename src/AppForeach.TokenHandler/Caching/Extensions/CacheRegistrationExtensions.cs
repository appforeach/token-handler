using AppForeach.TokenHandler.Configuration;
using Medallion.Threading;
using Medallion.Threading.Redis;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace AppForeach.TokenHandler.Caching.Extensions;

internal static class CacheRegistrationExtensions
{
    internal static IServiceCollection AddCacheServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Configure the shared Redis cache and distributed provider used by the session lock service.
        services.AddStackExchangeRedisCache(options => options.InstanceName = "TokenHandler_");
        services.AddOptions<RedisCacheOptions>()
            .Configure<IOptions<TokenHandlerOptions>>((redisOptions, tokenHandlerOptions) =>
                redisOptions.Configuration = tokenHandlerOptions.Value.CacheOptions.RedisConnectionString);
        services.TryAddSingleton<IConnectionMultiplexer>(serviceProvider => ConnectionMultiplexer.Connect(
            serviceProvider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value.CacheOptions.RedisConnectionString));
        services.TryAddSingleton<IDistributedLockProvider>(serviceProvider => new RedisDistributedSynchronizationProvider(
            serviceProvider.GetRequiredService<IConnectionMultiplexer>().GetDatabase()));

        services.TryAddSingleton<ICacheService, CacheService>();

        return services;
    }
}
