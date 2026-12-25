using AppForeach.TokenHandler.Logging;
using Microsoft.Extensions.Logging;
using System.Reflection;

namespace AppForeach.TokenHandler.Tests;

public class TokenHandlerEventIdsTests
{
    [Fact]
    public void EventIdsHaveStableNamesAndNumbers()
    {
        var events = typeof(TokenHandlerEventIds).GetFields(BindingFlags.Static | BindingFlags.NonPublic)
            .Select(field => (EventId)field.GetValue(null)!)
            .OrderBy(value => value.Id).ToArray();
        events.Select(value => value.Id).ShouldBe(Enumerable.Range(1000, events.Length));
        events.Length.ShouldBeLessThanOrEqualTo(100);
        events.Select(value => value.Name).ShouldBe(new[]
        {
            "RequestUnauthorized",
            "SessionCreated",
            "LogoutCompleted",
            "SessionExpired",
            "TokenRefreshSucceeded",
            "TokenRefreshFailed",
            "WorkerStarted",
            "WorkerStopped",
            "LoginFailed",
            "TicketFailed",
            "RevocationFailed",
            "UserInfoFailed",
            "LockFailed",
            "RenewalSkipped",
            "RetentionFallback",
            "RefreshDecision",
            "SessionBusy",
            "SessionRemoved",
            "SignOutFailed",
            "RefreshCheckStarted",
            "RefreshSessionIds",
        });
    }
}
