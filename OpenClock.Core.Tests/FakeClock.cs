using OpenClock.Core.Time;

namespace OpenClock.Core.Tests;

internal sealed class FakeClock : IClock
{
    public DateTimeOffset UtcNow { get; private set; }
    public TimeZoneInfo LocalTimeZone { get; private set; }

    public FakeClock(DateTimeOffset utcNow, TimeZoneInfo? localTimeZone = null)
    {
        UtcNow = utcNow.ToUniversalTime();
        LocalTimeZone = localTimeZone ?? TimeZoneInfo.CreateCustomTimeZone("KST-Test", TimeSpan.FromHours(9), "KST", "KST");
    }

    public DateTimeOffset LocalNow => TimeZoneInfo.ConvertTime(UtcNow, LocalTimeZone);

    public void Advance(TimeSpan delta) => UtcNow = UtcNow.Add(delta);

    public void SetUtc(DateTimeOffset utcNow) => UtcNow = utcNow.ToUniversalTime();

    public void SetLocal(int year, int month, int day, int hour, int minute, int second = 0)
    {
        var unspecified = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified);
        var offset = LocalTimeZone.GetUtcOffset(unspecified);
        UtcNow = new DateTimeOffset(unspecified, offset).ToUniversalTime();
    }

    public void SetLocalTimeZone(TimeZoneInfo timeZone) => LocalTimeZone = timeZone;
}
