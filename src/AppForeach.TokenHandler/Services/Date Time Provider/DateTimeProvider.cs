namespace AppForeach.TokenHandler.Services.Date_Time_Provider;

public sealed class DateTimeProvider : IDateTimeProvider
{
    public DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow;
}
