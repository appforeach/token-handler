using AppForeach.TokenHandler.Extensions;

namespace AppForeach.TokenHandler.Tests.Extensions;

public class TokenHandlerOptionsTests
{
    [Fact]
    public void Default_ReturnsNonNullInstance()
    {
        // Act
        var result = TokenHandlerOptions.Default;

        // Assert
        Assert.NotNull(result);
    }

    [Fact]
    public void Default_RefreshWindow_HasExpectedValue()
    {
        var result = TokenHandlerOptions.Default;

        Assert.Equal(TimeSpan.FromMinutes(5), result.RefreshBeforeExpirationInMinutes);
        Assert.Equal("localhost:6379", result.RedisConnectionString);
    }

    [Fact]
    public void Default_DoesNotSupplyOidcAuthorityOrCredentials()
    {
        var result = TokenHandlerOptions.Default;

        Assert.True(string.IsNullOrWhiteSpace(result.OidcOptions.Authority));
        Assert.True(string.IsNullOrWhiteSpace(result.OidcOptions.ClientId));
        Assert.True(string.IsNullOrWhiteSpace(result.OidcOptions.ClientSecret));
    }

    [Fact]
    public void Default_ReturnsNewInstanceEachTime()
    {
        // Act
        var result1 = TokenHandlerOptions.Default;
        var result2 = TokenHandlerOptions.Default;

        // Assert
        Assert.NotSame(result1, result2);
    }
}
