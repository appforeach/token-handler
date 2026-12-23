using System.Text.Json;
using AppForeach.TokenHandler.Tokens;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Poc.TimeMachine;

public static class TimeMachineExtensions
{
    public static IServiceCollection AddTimeMachine(this IServiceCollection services)
    {
        services.TryAddSingleton<TimeMachineDateTimeProvider>();
        services.RemoveAll<IDateTimeProvider>();
        services.AddSingleton<IDateTimeProvider>(provider => provider.GetRequiredService<TimeMachineDateTimeProvider>());
        return services;
    }

    public static IEndpointRouteBuilder MapTimeMachineEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/TimeMachine").AllowAnonymous();
        group.MapGet("/time", (TimeMachineDateTimeProvider clock) => clock.GetState());
        group.MapPut("/time", SetTime);
        group.MapDelete("/time", (TimeMachineDateTimeProvider clock) => clock.Reset());
        return endpoints;
    }

    private static IResult SetTime(JsonElement body, TimeMachineDateTimeProvider clock)
    {
        if (body.ValueKind != JsonValueKind.Object ||
            !body.TryGetProperty("utcNow", out var value) ||
            value.ValueKind != JsonValueKind.String ||
            !HasExplicitOffset(value.GetString()!) ||
            !value.TryGetDateTimeOffset(out var utcNow))
        {
            return Results.BadRequest("utcNow must be an ISO 8601 datetime with an explicit UTC offset.");
        }

        return Results.Ok(clock.SetUtcNow(utcNow));
    }

    private static bool HasExplicitOffset(string value) =>
        value.EndsWith('Z') || (value.Length >= 6 && value[^6] is '+' or '-' && value[^3] == ':');
}
