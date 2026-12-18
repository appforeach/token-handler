using AppForeach.TokenHandler.Services;
using AppForeach.TokenHandler.Services.Date_Time_Provider;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppForeach.TokenHandler.Utils;

internal static class Extensions
{
    internal static IServiceCollection AddUtils(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<ICacheService, CacheService>();
        services.TryAddSingleton<IDateTimeProvider, DateTimeProvider>();

        return services;
    }
}
