using Microsoft.AspNetCore.Authentication;
using System.Security.Claims;

namespace AppForeach.TokenHandler.Sessions.Extensions;

internal static class SessionExtensions
{
    public const string SessionIdClaimType = "token_handler_session_id";

    public static string? GetSessionId(this AuthenticateResult authenticationResult) =>
        authenticationResult.Principal?.GetSessionId();

    public static Claim? GetUserSubject(this ClaimsPrincipal? principal) =>
        principal?.FindFirst("sub") ?? principal?.FindFirst(ClaimTypes.NameIdentifier);

    public static string? GetGivenName(this ClaimsPrincipal? user) =>
        user?.FindFirst("given_name")?.Value ?? user?.FindFirst(ClaimTypes.GivenName)?.Value
        ?? user?.FindFirst("name")?.Value ?? user?.Identity?.Name;

    public static string? GetSurname(this ClaimsPrincipal? user) =>
        user?.FindFirst("family_name")?.Value ?? user?.FindFirst(ClaimTypes.Surname)?.Value;

    public static string GetSessionId(this AuthenticationTicket ticket) =>
        ticket.Principal.GetSessionId()
        ?? throw new InvalidOperationException($"The authentication ticket is missing the '{SessionIdClaimType}' claim.");

    private static string? GetSessionId(this ClaimsPrincipal principal) => principal.FindFirst(SessionIdClaimType)?.Value;
}
