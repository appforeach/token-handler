using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Options.Validators;

internal sealed class CacheOptionsValidator : IValidateOptions<CacheOptions>
{
    public ValidateOptionsResult Validate(string? name, CacheOptions options)
    {
        return string.IsNullOrWhiteSpace(options.RedisConnectionString)
            ? ValidateOptionsResult.Fail("Required configuration is missing: Redis:ConnectionString.")
            : ValidateOptionsResult.Success;
    }
}
