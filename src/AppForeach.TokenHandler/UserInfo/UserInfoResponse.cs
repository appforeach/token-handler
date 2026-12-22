using System.Text.Json.Serialization;

namespace AppForeach.TokenHandler.UserInfo;

/// <summary>Profile information from the authenticated token handler session.</summary>
public sealed record UserInfoResponse(
    [property: JsonPropertyName("sub")] string? Subject,
    [property: JsonPropertyName("preferred_username")] string? PreferredUsername,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("given_name")] string? GivenName,
    [property: JsonPropertyName("family_name")] string? FamilyName,
    [property: JsonPropertyName("email")] string? Email,
    [property: JsonPropertyName("email_verified")] bool? EmailVerified,
    [property: JsonPropertyName("roles")] string[] Roles);
