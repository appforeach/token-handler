using Moq;
using StackExchange.Redis;

namespace AppForeach.TokenHandler.Tests.Extensions;

internal static class TestRedisConnection
{
    public static IConnectionMultiplexer Create()
    {
        var values = new List<RedisValue>();
        var database = new Mock<IDatabase>();
        database.Setup(db => db.ListRange(It.IsAny<RedisKey>(), It.IsAny<long>(), It.IsAny<long>(), It.IsAny<CommandFlags>()))
            .Returns((RedisKey _, long _, long _, CommandFlags _) => values.ToArray());
        database.Setup(db => db.ListRightPush(
                It.IsAny<RedisKey>(), It.IsAny<RedisValue>(), It.IsAny<When>(), It.IsAny<CommandFlags>()))
            .Returns((RedisKey _, RedisValue value, When _, CommandFlags _) =>
            {
                values.Add(value);
                return values.Count;
            });
        var multiplexer = new Mock<IConnectionMultiplexer>();
        multiplexer.Setup(redis => redis.GetDatabase(It.IsAny<int>(), It.IsAny<object>())).Returns(database.Object);
        return multiplexer.Object;
    }
}
