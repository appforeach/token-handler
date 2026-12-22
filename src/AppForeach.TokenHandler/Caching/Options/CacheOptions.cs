namespace AppForeach.TokenHandler.Caching.Options;

public class CacheOptions
{
    public string RedisConnectionString { get; set; } = string.Empty;
    public string DataProtectionKeysRedisKey { get; set; } = "TokenHandler:DataProtectionKeys";
}
