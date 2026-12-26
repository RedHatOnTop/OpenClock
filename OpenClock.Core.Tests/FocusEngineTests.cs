using OpenClock.Core.Models;
using OpenClock.Core.Services;
using Xunit;

namespace OpenClock.Core.Tests;

public sealed class FocusEngineTests
{
    [Fact]
    public void PlanSession_RespectsSkipBreaksAndSchedulesCorrectBlocks()
    {
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        clock.SetLocal(2026, 12, 20, 9, 0, 0);
        var engine = new FocusEngine(clock);

        var p25 = engine.PlanSession(25, skipBreaks: false);
        Assert.Equal(1, p25.FocusBlockCount);
        Assert.Equal(0, p25.BreakCount);

        var p60 = engine.PlanSession(60, skipBreaks: false);
        Assert.Equal(2, p60.FocusBlockCount);
        Assert.Equal(1, p60.BreakCount);
        Assert.Equal(60, p60.Blocks.Sum(b => (int)b.Duration.TotalMinutes));

        var p90NoBreak = engine.PlanSession(90, skipBreaks: true);
        Assert.Equal(1, p90NoBreak.FocusBlockCount);
        Assert.Equal(0, p90NoBreak.BreakCount);
        Assert.Equal(TimeSpan.FromMinutes(90), p90NoBreak.Blocks[0].Duration);
    }

    [Fact]
    public void SessionPhases_TransitionsAndStreakMathAcrossDays()
    {
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        clock.SetLocal(2026, 12, 20, 9, 0, 0);
        var engine = new FocusEngine(clock);
        engine.SetDailyGoal(50);

        var transitions = new List<FocusPhaseCompletedEventArgs>();
        engine.PhaseCompleted += (_, e) => transitions.Add(e);

        var plan = engine.StartSession(60, skipBreaks: false);
        Assert.Equal(FocusPhase.Focus, engine.State.ActivePhase);

        // Complete first focus block (25m) -> transitions to ShortBreak.
        clock.Advance(plan.Blocks[0].Duration);
        engine.Tick();
        Assert.Equal(FocusPhase.ShortBreak, engine.State.ActivePhase);
        Assert.Equal(25, engine.State.CompletedMinutesToday);
        Assert.Equal(0, engine.State.StreakDays);

        // Complete break -> transitions to second focus block.
        clock.Advance(plan.Blocks[1].Duration);
        engine.Tick();
        Assert.Equal(FocusPhase.Focus, engine.State.ActivePhase);

        // Complete second focus block -> meets daily goal (55m >= 50m), streak = 1.
        clock.Advance(plan.Blocks[2].Duration);
        engine.Tick();
        Assert.Equal(FocusPhase.Idle, engine.State.ActivePhase);
        Assert.Equal(55, engine.State.CompletedMinutesToday);
        Assert.Equal(1, engine.State.StreakDays);
        Assert.True(transitions[^1].SessionCompleted);

        // Extra minutes same day must NOT double-increment streak.
        engine.RecordCompletedMinutes(30);
        Assert.Equal(85, engine.State.CompletedMinutesToday);
        Assert.Equal(1, engine.State.StreakDays);

        // Next day: daily minutes reset, streak preserved until meeting goal -> streak becomes 2.
        clock.SetLocal(2026, 12, 21, 9, 0, 0);
        Assert.Equal(0, engine.State.CompletedMinutesToday);
        Assert.Equal(1, engine.State.StreakDays);
        engine.RecordCompletedMinutes(50);
        Assert.Equal(2, engine.State.StreakDays);

        // Skip a full day (jump to 2026-12-23): streak resets to 0, meeting goal starts at 1.
        clock.SetLocal(2026, 12, 23, 9, 0, 0);
        Assert.Equal(0, engine.State.StreakDays);
        engine.RecordCompletedMinutes(50);
        Assert.Equal(1, engine.State.StreakDays);
    }

    [Fact]
    public void TaskCrud_SelectionAndCompletion()
    {
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        var engine = new FocusEngine(clock);

        var t1 = engine.AddTask("보고서 작성", selectForFocus: true);
        var t2 = engine.AddTask("메일 회신");
        Assert.Equal(t1.Id, engine.State.ActiveTaskId);

        engine.SelectTaskForFocus(t2.Id);
        Assert.Equal(t2.Id, engine.State.ActiveTaskId);
        Assert.False(engine.Tasks.First(t => t.Id == t1.Id).IsSelectedForFocus);
        Assert.True(engine.Tasks.First(t => t.Id == t2.Id).IsSelectedForFocus);

        engine.ToggleTaskComplete(t2.Id);
        Assert.Null(engine.State.ActiveTaskId);
        Assert.True(engine.Tasks.First(t => t.Id == t2.Id).IsCompleted);

        Assert.True(engine.DeleteTask(t1.Id));
        Assert.Single(engine.Tasks);
    }
}
