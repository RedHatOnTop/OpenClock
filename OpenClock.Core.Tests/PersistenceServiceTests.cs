using OpenClock.Core.Models;
using OpenClock.Core.Services;
using Xunit;

namespace OpenClock.Core.Tests;

public sealed class PersistenceServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _statePath;

    public PersistenceServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"OpenClockTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _statePath = Path.Combine(_tempDir, "state.json");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public void RoundTrip_SavesAndLoadsFullAppState()
    {
        var svc = new PersistenceService(_statePath);
        var state = AppState.CreateDefault();
        state.Settings.Theme = AppThemePreference.Dark;
        state.Settings.Use24HourFormat = true;
        state.Timers.Add(new TimerItem
        {
            Name = "라면",
            Duration = TimeSpan.FromMinutes(3),
            Remaining = TimeSpan.FromMinutes(3),
            SoundId = "alarm01",
        });
        state.Alarms.Add(new AlarmItem
        {
            Name = "기상",
            Hour24 = 6,
            Minute = 30,
            RepeatDays = new List<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Wednesday },
            SnoozeMinutes = 5,
        });
        state.Tasks.Add(new TaskItem { Title = "설계 문서 확인", IsSelectedForFocus = true });

        svc.Save(state);
        var loaded = svc.Load();

        Assert.Equal(AppThemePreference.Dark, loaded.Settings.Theme);
        Assert.True(loaded.Settings.Use24HourFormat);
        Assert.Single(loaded.Timers);
        Assert.Equal("라면", loaded.Timers[0].Name);
        Assert.Equal(TimeSpan.FromMinutes(3), loaded.Timers[0].Duration);
        Assert.Equal("alarm01", loaded.Timers[0].SoundId);
        Assert.Single(loaded.Alarms);
        Assert.Equal(6, loaded.Alarms[0].Hour24);
        Assert.Equal(30, loaded.Alarms[0].Minute);
        Assert.Equal(2, loaded.Alarms[0].RepeatDays.Count);
        Assert.Single(loaded.Tasks);
        Assert.True(loaded.Tasks[0].IsSelectedForFocus);
    }

    [Fact]
    public void ImmediateEditThenSave_RapidSequentialEditsNeverDropLatestValue()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 20, 6, 0, 0, TimeSpan.Zero));
        var svc = new PersistenceService(_statePath);
        var coordinator = new AppStateCoordinator(svc, clock);
        coordinator.Load();

        var timer = coordinator.Timers.AddTimer("초기", TimeSpan.FromMinutes(1), "alarm01");
        for (var s = 1; s <= 25; s++)
        {
            coordinator.Timers.UpdateTimer(timer.Id, $"편집 {s}", TimeSpan.FromSeconds(s * 10), "alarm08");
        }

        // Reload fresh coordinator directly from disk immediately.
        var reloaded = new AppStateCoordinator(new PersistenceService(_statePath), clock);
        reloaded.Load();

        var loadedTimer = Assert.Single(reloaded.Timers.Items);
        Assert.Equal("편집 25", loadedTimer.Name);
        Assert.Equal(TimeSpan.FromSeconds(250), loadedTimer.Duration);
        Assert.Equal(TimeSpan.FromSeconds(250), loadedTimer.Remaining);
        Assert.Equal("alarm08", loadedTimer.SoundId);
    }

    [Fact]
    public void Load_CorruptJson_BacksUpAndReturnsDefault()
    {
        File.WriteAllText(_statePath, "{ broken json !!!");
        var svc = new PersistenceService(_statePath);

        var loaded = svc.Load();

        Assert.NotNull(loaded);
        Assert.Single(loaded.WorldCities);
        var backups = Directory.GetFiles(_tempDir, "state.json.corrupt.*");
        Assert.Single(backups);
    }

    [Fact]
    public void SoundCatalog_ExposesTenOsSoundsAndMapsLegacyIds()
    {
        Assert.Equal(10, SoundCatalog.All.Count);
        Assert.Equal("차임벨", SoundCatalog.GetById("alarm01").DisplayNameKo);
        Assert.Equal("Alarm10.wav", SoundCatalog.GetById("alarm10").FileName);
        Assert.Equal("alarm01", SoundCatalog.NormalizeId("chime"));
        Assert.Equal("alarm01", SoundCatalog.NormalizeId("bell"));
        Assert.Equal("alarm07", SoundCatalog.NormalizeId("breeze"));
        Assert.Equal("alarm08", SoundCatalog.NormalizeId("pulse"));
        Assert.Equal("alarm09", SoundCatalog.NormalizeId("calm"));
    }
}
