using System.IdentityModel.Tokens.Jwt;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace AppForeach.TokenHandler.Tests.e2e.Sessions;

[Trait("Category", "E2E")]
[Trait("Category", "RedisIntegration")]
public sealed class TokenStorageTests : IAsyncLifetime
{
    private readonly RedisServiceContext _context = new();

    [Fact]
    public async Task StoredTokens_AreSharedUpdatedAndRemovedAcrossProviders()
    {
        var token = _context.CancellationToken;
        var original = CreateResponse("initial", TimeSpan.FromMinutes(10));
        var id = await _context.StoreAsync(original);
        Guid.TryParse(id, out _).ShouldBeTrue();
        (await _context.FirstTokens.GetSessionIdsAsync(token)).ShouldContain(id);
        (await _context.SecondTokens.GetSessionIdsAsync(token)).ShouldContain(id);
        (await _context.FirstTokens.GetAsync(id, token))!.Parameters.ShouldBe(original.Parameters);
        (await _context.SecondTokens.GetAsync(id, token))!.Parameters.ShouldBe(original.Parameters);

        var updated = CreateResponse("updated", TimeSpan.FromMinutes(20));
        await _context.SecondTokens.StoreAsync(id, updated, token);
        (await _context.FirstTokens.GetAsync(id, token))!.Parameters.ShouldBe(updated.Parameters);
        (await _context.SecondTokens.GetSessionIdsAsync(token)).Count(value => value == id).ShouldBe(1);

        await _context.SecondTokens.RemoveAsync(id, token);
        (await _context.FirstTokens.GetAsync(id, token)).ShouldBeNull();
        (await _context.FirstTokens.GetSessionIdsAsync(token)).ShouldNotContain(id);
        (await _context.SecondTokens.GetSessionIdsAsync(token)).ShouldNotContain(id);
    }

    [Fact]
    public async Task TokenRetention_UsesJwtExpirationAndUpdatesOnReplacement()
    {
        var original = CreateResponse("initial", TimeSpan.FromMinutes(10));
        var id = await _context.StoreAsync(original);
        var key = "token-handler:token:" + id;
        await _context.AssertTtlAsync(key, ReadExpiration(original.AccessToken).AddMinutes(5));

        var updated = CreateResponse("updated", TimeSpan.FromMinutes(20));
        await _context.SecondTokens.StoreAsync(id, updated, _context.CancellationToken);
        await _context.AssertTtlAsync(key, ReadExpiration(updated.AccessToken).AddMinutes(5));
    }

    [Theory]
    [InlineData("600", 15)]
    [InlineData(null, 5)]
    public async Task TokenRetention_UsesResponseLifetimeOrRetryFallback(string? expiresIn, int expectedMinutes)
    {
        var now = DateTimeOffset.UtcNow;
        var id = await _context.StoreAsync(new OpenIdConnectMessage
        {
            AccessToken = "opaque-access-token",
            ExpiresIn = expiresIn
        });
        await _context.AssertTtlAsync("token-handler:token:" + id, now.AddMinutes(expectedMinutes));
    }

    private static DateTimeOffset ReadExpiration(string token) =>
        new(new JwtSecurityTokenHandler().ReadJwtToken(token).ValidTo);

    private static OpenIdConnectMessage CreateResponse(string label, TimeSpan lifetime) => new()
    {
        AccessToken = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(expires: DateTime.UtcNow.Add(lifetime))),
        RefreshToken = $"{label}-refresh",
        IdToken = $"{label}-id",
        ExpiresIn = ((int)lifetime.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture),
        TokenType = "Bearer",
        Scope = "openid profile"
    };

    public Task InitializeAsync() => _context.InitializeAsync();
    public Task DisposeAsync() => _context.DisposeAsync();
}
