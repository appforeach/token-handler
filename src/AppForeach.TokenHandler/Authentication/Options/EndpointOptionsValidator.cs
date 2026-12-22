using AppForeach.TokenHandler.Configuration.Options;
using Microsoft.Extensions.Options;

namespace AppForeach.TokenHandler.Authentication.Options;

internal sealed class EndpointOptionsValidator : IValidateOptions<EndpointOptions>
{
    public ValidateOptionsResult Validate(string? name, EndpointOptions options)
    {
        const string settingPrefix = $"{nameof(TokenHandlerOptions)}.{nameof(TokenHandlerOptions.EndpointOptions)}";

        if (options.RoutePrefix is null)
            return ValidateOptionsResult.Fail($"{settingPrefix}.{nameof(options.RoutePrefix)} must not be null.");

        (string Name, string? Path)[] paths =
        [
            (nameof(options.LoginPath), options.LoginPath),
            (nameof(options.LogoutPath), options.LogoutPath),
            (nameof(options.UserInfoPath), options.UserInfoPath)
        ];

        foreach (var (settingName, path) in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
                return ValidateOptionsResult.Fail($"{settingPrefix}.{settingName} must not be empty.");
        }

        var clash = paths
            .GroupBy(entry => entry.Path!.Trim('/'), StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        return clash is null
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(
                $"{string.Join(" and ", clash.Select(entry => $"{settingPrefix}.{entry.Name}"))} are the same path '{clash.Key}'.");
    }
}
