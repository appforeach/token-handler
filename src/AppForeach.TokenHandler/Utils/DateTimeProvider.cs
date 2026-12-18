namespace AppForeach.TokenHandler.Services.Date_Time_Provider;

public interface IDateTimeProvider
{
    DateTimeOffset GetUtcNow();
}

public sealed class DateTimeProvider : IDateTimeProvider
{
    public DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow;
}

