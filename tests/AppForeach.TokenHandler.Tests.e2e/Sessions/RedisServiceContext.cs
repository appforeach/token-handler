using System.Collections.Concurrent;
using AppForeach.TokenHandler.Sessions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using StackExchange.Redis;

namespace AppForeach.TokenHandler.Tests.e2e.Sessions;

internal sealed class RedisServiceContext : IAsyncLifetime
{
    private readonly ConcurrentDictionary<string, byte> _sessions = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _deadline = new(TimeSpan.FromSeconds(30));

    public ServiceProvider First { get; } = RedisTestServices.Create(1);
    public ServiceProvider Second { get; } = RedisTestServices.Create(1);
    public CancellationToken CancellationToken => _deadline.Token;
    public ITokenStorageService FirstTokens => First.GetRequiredService<ITokenStorageService>();
    public ITokenStorageService SecondTokens => Second.GetRequiredService<ITokenStorageService>();
    public ITicketStorageService FirstTickets => First.GetRequiredService<ITicketStorageService>();
    public ITicketStorageService SecondTickets => Second.GetRequiredService<ITicketStorageService>();
    public IDatabase Database => First.GetDatabase();

    public async Task InitializeAsync()
    {
        try
        {
            var first = First.GetDatabase();
            var second = Second.GetDatabase();
            first.Database.ShouldBe(1);
            second.Database.ShouldBe(1);
            ReferenceEquals(first.Multiplexer, second.Multiplexer).ShouldBeFalse();
            await Task.WhenAll(first.PingAsync(), second.PingAsync()).WaitAsync(CancellationToken);
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException("Redis service tests require the local Compose Redis service on localhost:6379 (database 1).", exception);
        }
    }

    public string NewSessionId()
    {
        var id = Guid.NewGuid().ToString();
        _sessions.TryAdd(id, 0);
        return id;
    }

    public async Task<string> StoreAsync(OpenIdConnectMessage response)
    {
        var id = await FirstTokens.StoreAsync(response, CancellationToken);
        _sessions.TryAdd(id, 0);
        return id;
    }

    public async Task AssertTtlAsync(string key, DateTimeOffset expiresAt)
    {
        var ttl = await Database.KeyTimeToLiveAsync("TokenHandler_" + key).WaitAsync(CancellationToken);
        ttl.ShouldNotBeNull();
        var expected = expiresAt - DateTimeOffset.UtcNow;
        ttl.Value.ShouldBeInRange(expected.Subtract(TimeSpan.FromSeconds(3)), expected.Add(TimeSpan.FromSeconds(3)));
    }

    public async Task DisposeAsync()
    {
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var failures = new List<Exception>();
        try
        {
            foreach (var id in _sessions.Keys)
            {
                try
                {
                    await using var sessionLock = await First.GetRequiredService<ISessionLockService>()
                        .AcquireLockAsync(id, cleanup.Token);
                    await First.GetRequiredService<ISessionService>().RemoveAsync(id, sessionLock.CancellationToken);
                }
                catch (Exception exception)
                {
                    failures.Add(exception);
                }
            }
        }
        finally
        {
            _deadline.Dispose();
            await Second.DisposeAsync();
            await First.DisposeAsync();
        }

        if (failures.Count > 0)
            throw new AggregateException("Redis test session cleanup failed.", failures);
    }
}
