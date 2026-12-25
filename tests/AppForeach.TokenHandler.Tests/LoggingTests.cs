using AppForeach.TokenHandler.Logging;
using Microsoft.Extensions.Logging;
using Moq;

namespace AppForeach.TokenHandler.Tests;

public class LoggingTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("secret-bad-date")]
    public async Task ExpirationCompletesAfterRevocationTimeout(string? deadline)
    {
        var logger = new Recorder<AppForeach.TokenHandler.Sessions.SessionLifecycle>();
        var tokens = new Microsoft.IdentityModel.Protocols.OpenIdConnect.OpenIdConnectMessage { RefreshToken = "secret" };
        if (deadline is not null)
            tokens.SetParameter(AppForeach.TokenHandler.Sessions.SessionLifecycle.ExpirationParameter, deadline);
        AppForeach.TokenHandler.Sessions.SessionLifecycle.IsExpired(tokens, TimeSpan.FromMinutes(1), DateTimeOffset.UtcNow).ShouldBeTrue();
        var provider = new Moq.Mock<AppForeach.TokenHandler.Tokens.ITokenService>();
        var timeout = new TaskCanceledException("secret");
        provider.Setup(service => service.RevokeRefreshTokenAsync("secret", Moq.It.IsAny<CancellationToken>()))
            .ThrowsAsync(timeout);
        var sessions = new Moq.Mock<AppForeach.TokenHandler.Sessions.ISessionService>();

        await new AppForeach.TokenHandler.Sessions.SessionLifecycle(logger).ExpireAsync("secret", tokens, provider.Object,
            sessions.Object, CancellationToken.None);

        sessions.Verify(service => service.RemoveAsync("secret", CancellationToken.None), Moq.Times.Once);
        logger.Exceptions.ShouldHaveSingleItem().ShouldBeSameAs(timeout);
        logger.Records.Count.ShouldBe(2);
        logger.Records.First().ShouldContain("session secret", Case.Sensitive);
        logger.Records.Last().ShouldContain("Expired session secret.", Case.Sensitive);
    }

    internal sealed class Recorder<T> : ILogger<T>
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Records { get; } = new();
        public System.Collections.Concurrent.ConcurrentQueue<Exception> Exceptions { get; } = new();
        public bool IsEnabled(LogLevel level) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (exception is not null)
                Exceptions.Enqueue(exception);
            var fields = new List<string>();
            fields.Add(formatter(state, exception));
            foreach (var field in (IEnumerable<KeyValuePair<string, object?>>)(object)state!)
                fields.Add(field.ToString());
            Records.Enqueue(string.Join(" ", fields));
        }
    }
}
