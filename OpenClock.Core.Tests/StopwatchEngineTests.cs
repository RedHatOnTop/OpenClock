using OpenClock.Core.Models;
using OpenClock.Core.Services;
using Xunit;

namespace OpenClock.Core.Tests;

public sealed class StopwatchEngineTests
{
    [Fact]
    public void StartPauseLapAndDeltas_ComputesAccurateValues()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 20, 6, 0, 0, TimeSpan.Zero));
        var sw = new StopwatchEngine(clock);

        Assert.Null(sw.RecordLap()); // Reset state ignores lap.

        sw.Start();
        clock.Advance(TimeSpan.FromSeconds(10));
        var lap1 = sw.RecordLap()!;
        Assert.Equal(1, lap1.Index);
        Assert.Equal(TimeSpan.FromSeconds(10), lap1.LapDuration);
        Assert.Equal(TimeSpan.FromSeconds(10), lap1.TotalDuration);
        Assert.Null(lap1.DeltaFromPrevious);

        clock.Advance(TimeSpan.FromSeconds(7)); // Fastest lap (7s, delta -3s)
        var lap2 = sw.RecordLap()!;
        Assert.Equal(2, lap2.Index);
        Assert.Equal(TimeSpan.FromSeconds(7), lap2.LapDuration);
        Assert.Equal(TimeSpan.FromSeconds(17), lap2.TotalDuration);
        Assert.Equal(TimeSpan.FromSeconds(-3), lap2.DeltaFromPrevious);

        sw.Pause();
        clock.Advance(TimeSpan.FromSeconds(30)); // Ignored while paused.
        sw.Start();
        clock.Advance(TimeSpan.FromSeconds(12)); // Slowest lap (12s, delta +5s)
        var lap3 = sw.RecordLap()!;
        Assert.Equal(TimeSpan.FromSeconds(12), lap3.LapDuration);
        Assert.Equal(TimeSpan.FromSeconds(29), lap3.TotalDuration);
        Assert.Equal(TimeSpan.FromSeconds(5), lap3.DeltaFromPrevious);

        Assert.Equal(2, sw.FastestLapIndex);
        Assert.Equal(3, sw.SlowestLapIndex);

        sw.Reset();
        Assert.Equal(StopwatchState.Reset, sw.State);
        Assert.Equal(TimeSpan.Zero, sw.Elapsed);
        Assert.Empty(sw.Laps);
    }
}
