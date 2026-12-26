using OpenClock.Core.Models;
using OpenClock.Core.Services;
using Xunit;

namespace OpenClock.Core.Tests;

public sealed class AlarmSchedulerTests
{
    [Fact]
    public void ComputeNextTrigger_OneShotTodayVsTomorrow()
    {
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        clock.SetLocal(2026, 12, 20, 8, 0, 0);
        var scheduler = new AlarmScheduler(clock);

        var laterToday = scheduler.AddAlarm("오전", 9, 30);
        var earlierTime = scheduler.AddAlarm("내일", 7, 15);

        Assert.Equal(new DateTime(2026, 12, 20, 9, 30, 0), scheduler.ComputeNextTriggerLocal(laterToday)!.Value.DateTime);
        Assert.Equal(new DateTime(2026, 12, 21, 7, 15, 0), scheduler.ComputeNextTriggerLocal(earlierTime)!.Value.DateTime);
    }

    [Fact]
    public void ComputeNextTrigger_RepeatDaysWrapsAcrossWeekend()
    {
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        // 2026-12-18 is Friday.
        clock.SetLocal(2026, 12, 18, 10, 0, 0);
        var scheduler = new AlarmScheduler(clock);

        var weekdays = scheduler.AddAlarm(
            "평일 기상",
            7,
            0,
            new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday });

        var next = scheduler.ComputeNextTriggerLocal(weekdays);
        Assert.NotNull(next);
        Assert.Equal(new DateTime(2026, 12, 21, 7, 0, 0), next!.Value.DateTime);
        Assert.Equal(DayOfWeek.Monday, next.Value.DayOfWeek);
    }

    [Fact]
    public void CheckDueAlarms_SnoozeAndDismissLifecycle()
    {
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        clock.SetLocal(2026, 12, 20, 7, 0, 0);
        var scheduler = new AlarmScheduler(clock);
        var events = new List<AlarmTriggeredEventArgs>();
        scheduler.AlarmTriggered += (_, e) => events.Add(e);

        var alarm = scheduler.AddAlarm("기상", 7, 0, snoozeMinutes: 10);

        scheduler.CheckDueAlarms();
        scheduler.CheckDueAlarms(); // Must not duplicate in same minute.
        Assert.Single(events);
        Assert.False(events[0].IsSnooze);
        Assert.False(scheduler.GetById(alarm.Id)!.IsEnabled); // One-shot disabled after trigger.

        // Snooze re-enables and shifts trigger forward by 10 min.
        scheduler.Snooze(alarm.Id);
        var snoozed = scheduler.GetById(alarm.Id)!;
        Assert.True(snoozed.IsEnabled);
        Assert.Equal(new DateTime(2026, 12, 20, 7, 10, 0), scheduler.ComputeNextTriggerLocal(snoozed)!.Value.DateTime);

        clock.Advance(TimeSpan.FromMinutes(9));
        scheduler.CheckDueAlarms();
        Assert.Single(events);

        clock.Advance(TimeSpan.FromMinutes(1));
        scheduler.CheckDueAlarms();
        Assert.Equal(2, events.Count);
        Assert.True(events[1].IsSnooze);

        scheduler.Dismiss(alarm.Id);
        Assert.False(scheduler.GetById(alarm.Id)!.IsEnabled);
    }

    [Fact]
    public void ComputeNextTrigger_HandlesDstSpringForwardGracefully()
    {
        TimeZoneInfo nyTz;
        try
        {
            nyTz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        }
        catch (TimeZoneNotFoundException)
        {
            return;
        }

        // 2026-03-08 02:00 jumps to 03:00 in America/New_York.
        var clock = new FakeClock(DateTimeOffset.UtcNow, nyTz);
        clock.SetLocal(2026, 3, 8, 1, 30, 0);
        var scheduler = new AlarmScheduler(clock);
        var alarm = scheduler.AddAlarm("DST", 2, 30);

        var next = scheduler.ComputeNextTriggerLocal(alarm);
        Assert.NotNull(next);
        Assert.Equal(new DateTime(2026, 3, 8, 3, 0, 0), next!.Value.DateTime);
    }

    [Fact]
    public void ImmediateEditThenSave_AlarmUpdatesPersistImmediately()
    {
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        clock.SetLocal(2026, 12, 20, 6, 0, 0);
        var tempPath = Path.Combine(Path.GetTempPath(), $"OpenClockAlarm_{Guid.NewGuid():N}.json");
        try
        {
            var coordinator = new AppStateCoordinator(new PersistenceService(tempPath), clock);
            coordinator.Load();
            var alarm = coordinator.Alarms.AddAlarm("기본", 7, 0);
            coordinator.Alarms.UpdateAlarm(
                alarm.Id,
                "출근",
                6,
                45,
                new[] { DayOfWeek.Monday, DayOfWeek.Friday },
                "alarm09",
                snoozeMinutes: 15,
                isEnabled: true);

            var reload = new AppStateCoordinator(new PersistenceService(tempPath), clock);
            reload.Load();
            var saved = Assert.Single(reload.Alarms.Items);
            Assert.Equal("출근", saved.Name);
            Assert.Equal(6, saved.Hour24);
            Assert.Equal(45, saved.Minute);
            Assert.Equal("alarm09", saved.SoundId);
            Assert.Equal(15, saved.SnoozeMinutes);
            Assert.Equal(2, saved.RepeatDays.Count);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }
}
