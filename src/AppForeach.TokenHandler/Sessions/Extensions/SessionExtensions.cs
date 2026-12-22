using Microsoft.AspNetCore.Authentication;
using System.Security.Claims;

namespace AppForeach.TokenHandler.Sessions.Extensions;

internal static class SessionExtensions
{
    public const string SessionIdClaimType = "token_handler_session_id";

    public static string? GetSessionId(this AuthenticateResult authenticationResult) =>
        authenticationResult.Principal?.GetSessionId();

    public static string GetSessionId(this AuthenticationTicket ticket) =>
        ticket.Principal.GetSessionId()
        ?? throw new InvalidOperationException($"The authentication ticket is missing the '{SessionIdClaimType}' claim.");

    private static string? GetSessionId(this ClaimsPrincipal principal) => principal.FindFirst(SessionIdClaimType)?.Value;
}
