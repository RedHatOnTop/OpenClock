using OpenClock.Core.Models;
using OpenClock.Core.Services;
using Xunit;

namespace OpenClock.Core.Tests;

public sealed class TimerEngineTests
{
    private static FakeClock CreateClock() =>
        new(new DateTimeOffset(2026, 12, 20, 6, 0, 0, TimeSpan.Zero));

    [Fact]
    public void ImmediateEditThenSave_PreservesExactUpdatedDurationAndName()
    {
        var clock = CreateClock();
        var tempPath = Path.Combine(Path.GetTempPath(), $"OpenClockTimer_{Guid.NewGuid():N}.json");
        try
        {
            var coordinator = new AppStateCoordinator(new PersistenceService(tempPath), clock);
            coordinator.Load();
            var created = coordinator.Timers.AddTimer("집중", TimeSpan.FromMinutes(1), "alarm01");

            // Simulate rapid edit right after open: change name + duration + sound with zero wait.
            coordinator.Timers.UpdateTimer(created.Id, "파스타", TimeSpan.FromMinutes(8) + TimeSpan.FromSeconds(30), "alarm02");

            var reload = new AppStateCoordinator(new PersistenceService(tempPath), clock);
            reload.Load();
            var saved = Assert.Single(reload.Timers.Items);
            Assert.Equal("파스타", saved.Name);
            Assert.Equal(TimeSpan.FromMinutes(8) + TimeSpan.FromSeconds(30), saved.Duration);
            Assert.Equal(TimeSpan.FromMinutes(8) + TimeSpan.FromSeconds(30), saved.Remaining);
            Assert.Equal("alarm02", saved.SoundId);
            Assert.Equal(TimerStatus.Idle, saved.Status);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void CountdownPauseResumeReset_TracksAccurateRemaining()
    {
        var clock = CreateClock();
        var engine = new TimerEngine(clock);
        var t = engine.AddTimer("테스트", TimeSpan.FromMinutes(2));

        engine.Start(t.Id);
        clock.Advance(TimeSpan.FromSeconds(45));
        Assert.Equal(TimeSpan.FromSeconds(75), engine.GetDisplayRemaining(t.Id));

        engine.Pause(t.Id);
        clock.Advance(TimeSpan.FromSeconds(60)); // Paused time must NOT count.
        Assert.Equal(TimeSpan.FromSeconds(75), engine.GetDisplayRemaining(t.Id));
        Assert.Equal(TimerStatus.Paused, engine.GetById(t.Id)!.Status);

        engine.Start(t.Id);
        clock.Advance(TimeSpan.FromSeconds(25));
        Assert.Equal(TimeSpan.FromSeconds(50), engine.GetDisplayRemaining(t.Id));

        engine.Reset(t.Id);
        var reset = engine.GetById(t.Id)!;
        Assert.Equal(TimerStatus.Idle, reset.Status);
        Assert.Equal(TimeSpan.FromMinutes(2), reset.Remaining);
    }

    [Fact]
    public void AddOneMinute_WorksWhenRunningPausedAndCompleted()
    {
        var clock = CreateClock();
        var engine = new TimerEngine(clock);
        var t = engine.AddTimer("추가", TimeSpan.FromSeconds(30));

        engine.Start(t.Id);
        clock.Advance(TimeSpan.FromSeconds(10));
        engine.AddOneMinute(t.Id);
        Assert.Equal(TimeSpan.FromSeconds(80), engine.GetDisplayRemaining(t.Id));

        engine.Pause(t.Id);
        engine.AddOneMinute(t.Id);
        Assert.Equal(TimeSpan.FromSeconds(140), engine.GetDisplayRemaining(t.Id));

        engine.Start(t.Id);
        clock.Advance(TimeSpan.FromSeconds(140));
        engine.Tick();
        Assert.Equal(TimerStatus.Completed, engine.GetById(t.Id)!.Status);

        engine.AddOneMinute(t.Id);
        var restarted = engine.GetById(t.Id)!;
        Assert.Equal(TimerStatus.Running, restarted.Status);
        Assert.Equal(TimeSpan.FromMinutes(1), engine.GetDisplayRemaining(t.Id));
    }

    [Fact]
    public void Tick_FiresTimerCompletedExactlyOnce()
    {
        var clock = CreateClock();
        var engine = new TimerEngine(clock);
        var fired = 0;
        engine.TimerCompleted += (_, _) => fired++;

        var t = engine.AddTimer("알림", TimeSpan.FromSeconds(15), autoStart: true);
        clock.Advance(TimeSpan.FromSeconds(15));

        engine.Tick();
        engine.Tick();
        engine.Tick();

        Assert.Equal(1, fired);
        Assert.Equal(TimerStatus.Completed, engine.GetById(t.Id)!.Status);
        Assert.Equal(TimeSpan.Zero, engine.GetDisplayRemaining(t.Id));
    }
}
