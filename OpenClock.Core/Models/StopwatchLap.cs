namespace OpenClock.Core.Models;

public enum StopwatchState
{
    Reset = 0,
    Running = 1,
    Paused = 2,
}

public sealed class StopwatchLap
{
    public int Index { get; set; }
    public TimeSpan LapDuration { get; set; }
    public TimeSpan TotalDuration { get; set; }
    public TimeSpan? DeltaFromPrevious { get; set; }
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;

    public StopwatchLap Clone() => new()
    {
        Index = Index,
        LapDuration = LapDuration,
        TotalDuration = TotalDuration,
        DeltaFromPrevious = DeltaFromPrevious,
        TimestampUtc = TimestampUtc,
    };
}

public sealed class StopwatchSnapshot
{
    public StopwatchState State { get; set; } = StopwatchState.Reset;
    public TimeSpan AccumulatedElapsed { get; set; } = TimeSpan.Zero;
    public DateTimeOffset? RunStartedUtc { get; set; }
    public List<StopwatchLap> Laps { get; set; } = new();

    public StopwatchSnapshot Clone() => new()
    {
        State = State,
        AccumulatedElapsed = AccumulatedElapsed,
        RunStartedUtc = RunStartedUtc,
        Laps = Laps.Select(l => l.Clone()).ToList(),
    };
}
