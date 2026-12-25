using Microsoft.Extensions.Logging;

namespace AppForeach.TokenHandler.Logging;

internal static class TokenHandlerEventIds
{
    internal static readonly EventId RequestUnauthorized = new(1000, nameof(RequestUnauthorized));
    internal static readonly EventId SessionCreated = new(1001, nameof(SessionCreated));
    internal static readonly EventId LogoutCompleted = new(1002, nameof(LogoutCompleted));
    internal static readonly EventId SessionExpired = new(1003, nameof(SessionExpired));
    internal static readonly EventId TokenRefreshSucceeded = new(1004, nameof(TokenRefreshSucceeded));
    internal static readonly EventId TokenRefreshFailed = new(1005, nameof(TokenRefreshFailed));
    internal static readonly EventId WorkerStarted = new(1006, nameof(WorkerStarted));
    internal static readonly EventId WorkerStopped = new(1007, nameof(WorkerStopped));
    internal static readonly EventId LoginFailed = new(1008, nameof(LoginFailed));
    internal static readonly EventId TicketFailed = new(1009, nameof(TicketFailed));
    internal static readonly EventId RevocationFailed = new(1010, nameof(RevocationFailed));
    internal static readonly EventId UserInfoFailed = new(1011, nameof(UserInfoFailed));
    internal static readonly EventId LockFailed = new(1012, nameof(LockFailed));
    internal static readonly EventId RenewalSkipped = new(1013, nameof(RenewalSkipped));
    internal static readonly EventId RetentionFallback = new(1014, nameof(RetentionFallback));
    internal static readonly EventId RefreshDecision = new(1015, nameof(RefreshDecision));
    internal static readonly EventId SessionBusy = new(1016, nameof(SessionBusy));
    internal static readonly EventId SessionRemoved = new(1017, nameof(SessionRemoved));
    internal static readonly EventId SignOutFailed = new(1018, nameof(SignOutFailed));
    internal static readonly EventId RefreshCheckStarted = new(1019, nameof(RefreshCheckStarted));
    internal static readonly EventId RefreshSessionIds = new(1020, nameof(RefreshSessionIds));
}
