using AppForeach.TokenHandler.Services;
using Microsoft.AspNetCore.Authentication;

namespace AppForeach.TokenHandler.Extensions;

internal static class AuthenticationResultExtensions
{
    public static string? GetSessionId(this AuthenticateResult authenticationResult) =>
        authenticationResult.Principal?.FindFirst(SessionStore.SessionIdClaimType)?.Value;
}
