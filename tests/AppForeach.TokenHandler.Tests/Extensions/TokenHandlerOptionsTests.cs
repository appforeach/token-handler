using AppForeach.TokenHandler.Extensions;

namespace AppForeach.TokenHandler.Tests.Extensions;

public class TokenHandlerOptionsTests
{
    [Fact]
    public void RefreshWindow_DefaultsToFiveMinutes()
    {
        var options = new TokenHandlerOptions();

        Assert.Equal(TimeSpan.FromMinutes(5), options.AccessTokenOptions.RefreshBeforeExpirationInMinutes);
        Assert.NotNull(options.CacheOptions);
        Assert.NotNull(options.AccessTokenOptions);
        Assert.NotNull(options.RefreshTokenOptions);
        Assert.Equal(TimeSpan.Zero, options.RefreshTokenOptions.AbsoluteExpirationInMinutes);
    }
}
