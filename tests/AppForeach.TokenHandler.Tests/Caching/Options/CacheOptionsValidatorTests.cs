using AppForeach.TokenHandler.Caching.Options;

namespace AppForeach.TokenHandler.Tests.Caching.Options;

public class CacheOptionsValidatorTests
{
    [Fact]
    public void CacheOptionsValidator_ReportsMissingRedisConnectionString()
    {
        var result = new CacheOptionsValidator().Validate(Microsoft.Extensions.Options.Options.DefaultName, new CacheOptions());

        Assert.True(result.Failed);
        Assert.Contains("Redis:ConnectionString", result.FailureMessage);
    }
}
