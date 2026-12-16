using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Options.Validators;

internal sealed class CacheOptionsValidator : IValidateOptions<TokenHandlerOptions>
{
    public ValidateOptionsResult Validate(string? name, TokenHandlerOptions options)
    {
        return string.IsNullOrWhiteSpace(options.CacheOptions?.RedisConnectionString)
            ? ValidateOptionsResult.Fail("Required configuration is missing: Redis:ConnectionString.")
            : ValidateOptionsResult.Success;
    }
}
