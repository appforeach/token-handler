internal sealed class KeycloakOptions
{
    public string? Authority { get; set; }
    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }
    public List<string>? AdditionalScopes { get; set; }
}
