namespace OpenClock.Core.Models;

public enum FocusPhase
{
    Idle = 0,
    Focus = 1,
    ShortBreak = 2,
    LongBreak = 3,
}

public sealed record FocusBlockPlan(
    FocusPhase Phase,
    TimeSpan Duration,
    int BlockIndex);

public sealed record FocusSessionPlan(
    int TotalMinutes,
    bool SkipBreaks,
    int FocusBlockCount,
    int BreakCount,
    IReadOnlyList<FocusBlockPlan> Blocks);

public sealed class FocusSessionRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset CompletedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string LocalDateKey { get; set; } = string.Empty;
    public int CompletedMinutes { get; set; }
    public Guid? TaskId { get; set; }
    public string? TaskTitle { get; set; }

    public FocusSessionRecord Clone() => new()
    {
        Id = Id,
        CompletedAtUtc = CompletedAtUtc,
        LocalDateKey = LocalDateKey,
        CompletedMinutes = CompletedMinutes,
        TaskId = TaskId,
        TaskTitle = TaskTitle,
    };
}

public sealed class FocusState
{
    public int DefaultSessionMinutes { get; set; } = 30;
    public int FocusBlockMinutes { get; set; } = 25;
    public int ShortBreakMinutes { get; set; } = 5;
    public int LongBreakMinutes { get; set; } = 15;
    public bool SkipBreaks { get; set; }
    public int DailyGoalMinutes { get; set; } = 120;
    public int CompletedMinutesToday { get; set; }
    public int TodayCompletedSessions { get; set; }
    public int StreakDays { get; set; }
    public string? CurrentTrackingDateKey { get; set; }
    public string? LastGoalCompletedDateKey { get; set; }
    public string SelectedSoundId { get; set; } = SoundCatalog.DefaultFocusSoundId;

    public FocusPhase ActivePhase { get; set; } = FocusPhase.Idle;
    public bool IsRunning { get; set; }
    public bool IsPaused { get; set; }
    public int PlannedTotalMinutes { get; set; }
    public int CurrentBlockIndex { get; set; }
    public List<FocusBlockPlan> ActivePlanBlocks { get; set; } = new();
    public TimeSpan PhaseDuration { get; set; } = TimeSpan.Zero;
    public TimeSpan PhaseRemaining { get; set; } = TimeSpan.Zero;
    public DateTimeOffset? PhaseTargetEndUtc { get; set; }
    public Guid? ActiveTaskId { get; set; }

    public List<FocusSessionRecord> History { get; set; } = new();

    public FocusState Clone() => new()
    {
        DefaultSessionMinutes = DefaultSessionMinutes,
        FocusBlockMinutes = FocusBlockMinutes,
        ShortBreakMinutes = ShortBreakMinutes,
        LongBreakMinutes = LongBreakMinutes,
        SkipBreaks = SkipBreaks,
        DailyGoalMinutes = DailyGoalMinutes,
        CompletedMinutesToday = CompletedMinutesToday,
        TodayCompletedSessions = TodayCompletedSessions,
        StreakDays = StreakDays,
        CurrentTrackingDateKey = CurrentTrackingDateKey,
        LastGoalCompletedDateKey = LastGoalCompletedDateKey,
        SelectedSoundId = SelectedSoundId,
        ActivePhase = ActivePhase,
        IsRunning = IsRunning,
        IsPaused = IsPaused,
        PlannedTotalMinutes = PlannedTotalMinutes,
        CurrentBlockIndex = CurrentBlockIndex,
        ActivePlanBlocks = new List<FocusBlockPlan>(ActivePlanBlocks),
        PhaseDuration = PhaseDuration,
        PhaseRemaining = PhaseRemaining,
        PhaseTargetEndUtc = PhaseTargetEndUtc,
        ActiveTaskId = ActiveTaskId,
        History = History.Select(h => h.Clone()).ToList(),
    };
}
