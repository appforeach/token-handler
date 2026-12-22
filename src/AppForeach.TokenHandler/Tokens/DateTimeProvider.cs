namespace AppForeach.TokenHandler.Tokens;

public interface IDateTimeProvider
{
    DateTimeOffset GetUtcNow();
}

public sealed class DateTimeProvider : IDateTimeProvider
{
    public DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow;
}

