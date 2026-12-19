using AppForeach.TokenHandler.Services;
using AppForeach.TokenHandler.Services.Date_Time_Provider;
using AppForeach.TokenHandler.Options;
using Medallion.Threading;
using Medallion.Threading.Redis;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace AppForeach.TokenHandler.Utils;

internal static class Extensions
{
    internal static IServiceCollection AddUtils(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Configure the shared Redis cache and lock provider used by CacheService.
        services.AddStackExchangeRedisCache(options => options.InstanceName = "TokenHandler_");
        services.AddOptions<RedisCacheOptions>()
            .Configure<IOptions<TokenHandlerOptions>>((redisOptions, tokenHandlerOptions) =>
                redisOptions.Configuration = tokenHandlerOptions.Value.CacheOptions.RedisConnectionString);
        services.TryAddSingleton<IConnectionMultiplexer>(serviceProvider => ConnectionMultiplexer.Connect(
            serviceProvider.GetRequiredService<IOptions<TokenHandlerOptions>>().Value.CacheOptions.RedisConnectionString));
        services.TryAddSingleton<IDistributedLockProvider>(serviceProvider => new RedisDistributedSynchronizationProvider(
            serviceProvider.GetRequiredService<IConnectionMultiplexer>().GetDatabase()));

        services.TryAddSingleton<ICacheService, CacheService>();
        services.TryAddSingleton<IDateTimeProvider, DateTimeProvider>();

        return services;
    }
}
