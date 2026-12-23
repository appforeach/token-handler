namespace AppForeach.TokenHandler.Tokens;

public interface IDateTimeProvider
{
    DateTimeOffset GetUtcNow();

    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}

public sealed class DateTimeProvider : IDateTimeProvider
{
    public DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow;

    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) =>
        Task.Delay(delay, cancellationToken);
}

