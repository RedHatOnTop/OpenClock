namespace OpenClock.Core.Time;

public interface IClock
{
    DateTimeOffset UtcNow { get; }
    TimeZoneInfo LocalTimeZone { get; }
    DateTimeOffset LocalNow => TimeZoneInfo.ConvertTime(UtcNow, LocalTimeZone);
}

public sealed class SystemClock : IClock
{
    public static SystemClock Instance { get; } = new();

    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;

    public TimeZoneInfo LocalTimeZone => TimeZoneInfo.Local;

    public DateTimeOffset LocalNow => TimeZoneInfo.ConvertTime(UtcNow, LocalTimeZone);
}
