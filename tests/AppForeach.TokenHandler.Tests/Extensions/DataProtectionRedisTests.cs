using AppForeach.TokenHandler.Extensions;
using AppForeach.TokenHandler.Options;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.StackExchangeRedis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Moq;
using StackExchange.Redis;

namespace AppForeach.TokenHandler.Tests.Extensions;

public class DataProtectionRedisTests
{
    [Fact]
    public void AddTokenHandler_ConfiguresRedisXmlRepositoryFromCacheOptions()
    {
        var multiplexer = new Mock<IConnectionMultiplexer>();
        var services = new ServiceCollection();
        services.AddSingleton(multiplexer.Object);
        RegisterTokenHandler(services, "custom-keyring");
        using var provider = services.BuildServiceProvider();

        var keyOptions = provider.GetRequiredService<IOptions<KeyManagementOptions>>().Value;

        Assert.IsType<RedisXmlRepository>(keyOptions.XmlRepository);
        Assert.NotNull(provider.GetRequiredService<IDataProtectionProvider>());
    }

    [Fact]
    public void DataProtectionProvidersWithSharedRedisKeyCanUnprotectEachOthersPayloads()
    {
        var elements = new List<RedisValue>();
        var database = new Mock<IDatabase>();
        database.Setup(db => db.ListRange(It.IsAny<RedisKey>(), It.IsAny<long>(), It.IsAny<long>(), It.IsAny<CommandFlags>()))
            .Returns((RedisKey _, long _, long _, CommandFlags _) => elements.ToArray());
        database.Setup(db => db.ListRightPush(
                It.IsAny<RedisKey>(), It.IsAny<RedisValue>(), It.IsAny<When>(), It.IsAny<CommandFlags>()))
            .Returns((RedisKey _, RedisValue value, When _, CommandFlags _) =>
            {
                elements.Add(value);
                return elements.Count;
            });
        var multiplexer = new Mock<IConnectionMultiplexer>();
        multiplexer.Setup(redis => redis.GetDatabase(It.IsAny<int>(), It.IsAny<object>())).Returns(database.Object);

        using var first = CreateProvider(multiplexer.Object);
        using var second = CreateProvider(multiplexer.Object);
        var firstProtector = first.GetRequiredService<IDataProtectionProvider>().CreateProtector("token-handler-test");
        var secondProtector = second.GetRequiredService<IDataProtectionProvider>().CreateProtector("token-handler-test");

        var protectedValue = firstProtector.Protect("shared-payload");

        Assert.Equal("shared-payload", secondProtector.Unprotect(protectedValue));
        database.Verify(db => db.ListRightPush("TokenHandler:DataProtectionKeys", It.IsAny<RedisValue>(), It.IsAny<When>(), It.IsAny<CommandFlags>()), Times.AtLeastOnce);
    }

    private static ServiceProvider CreateProvider(IConnectionMultiplexer multiplexer)
    {
        var services = new ServiceCollection();
        services.AddSingleton(multiplexer);
        RegisterTokenHandler(services, "TokenHandler:DataProtectionKeys");
        return services.BuildServiceProvider();
    }

    private static void RegisterTokenHandler(IServiceCollection services, string redisKey) =>
        services.AddTokenHandler(options =>
        {
            options.CacheOptions.RedisConnectionString = "redis.example:6379";
            options.CacheOptions.DataProtectionKeysRedisKey = redisKey;
            options.ConfigureOidcOptions = oidcOptions =>
            {
                oidcOptions.Authority = "https://idp.example/realms/test";
                oidcOptions.ClientId = "bff";
                oidcOptions.ClientSecret = "secret";
            };
        });
}
