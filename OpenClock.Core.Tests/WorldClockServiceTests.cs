using OpenClock.Core.Models;
using OpenClock.Core.Services;
using Xunit;

namespace OpenClock.Core.Tests;

public sealed class WorldClockServiceTests
{
    [Fact]
    public void GetCityTimeInfo_ConvertsTimeZonesAndDayDeltaCorrectly()
    {
        // 2026-12-20 06:00 UTC -> Seoul is 2026-12-20 15:00 (+9), New York (EST -5) is 2026-12-20 01:00 (-14h)
        var seoulTz = WorldClockService.ResolveTimeZone("Korea Standard Time");
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 20, 6, 0, 0, TimeSpan.Zero), seoulTz);
        var svc = new WorldClockService(clock);

        var ny = svc.SearchCatalog("뉴욕").First();
        var info = svc.GetCityTimeInfo(ny);

        Assert.Equal(1, info.CityLocalTime.Hour);
        Assert.Equal(TimeSpan.FromHours(-14), info.OffsetFromLocal);
        Assert.Equal(0, info.DayDeltaFromLocal);
        Assert.Equal("오늘", info.DayDeltaLabelKo);
        Assert.False(info.IsDaytime);
        Assert.Equal(DaylightPhase.Night, info.DaylightPhase);
        Assert.Equal("-14시간", info.OffsetLabelKo);

        // Shift to 2026-12-19 20:00 UTC -> Seoul is 2026-12-20 05:00, New York is 2026-12-19 15:00 (어제, Daytime!)
        clock.SetUtc(new DateTimeOffset(2026, 12, 19, 20, 0, 0, TimeSpan.Zero));
        var prevDayInfo = svc.GetCityTimeInfo(ny);
        Assert.Equal(-1, prevDayInfo.DayDeltaFromLocal);
        Assert.Equal("어제", prevDayInfo.DayDeltaLabelKo);
        Assert.True(prevDayInfo.IsDaytime);
    }

    [Fact]
    public void CompareAtLocalOffset_AndSearchCatalog()
    {
        var seoulTz = WorldClockService.ResolveTimeZone("Korea Standard Time");
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero), seoulTz);
        var svc = new WorldClockService(clock);

        svc.AddCity(svc.SearchCatalog("Seoul").First());
        svc.AddCity(svc.SearchCatalog("Tokyo").First());
        svc.AddCity(svc.SearchCatalog("London").First());

        var shifted = svc.CompareAtLocalOffset(TimeSpan.FromHours(12));
        Assert.Equal(3, shifted.Count);
        Assert.Equal(21, shifted[0].CityLocalTime.Hour); // Seoul 09:00 + 12h = 21:00
        Assert.Equal(12, shifted[2].CityLocalTime.Hour); // London 00:00 + 12h = 12:00
    }
}
