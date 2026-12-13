namespace AppForeach.TokenHandler.Services.Date_Time_Provider;

public interface IDateTimeProvider
{
    DateTimeOffset GetUtcNow();
}
