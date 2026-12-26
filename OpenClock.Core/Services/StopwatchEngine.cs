using OpenClock.Core.Models;
using OpenClock.Core.Time;

namespace OpenClock.Core.Services;

public sealed class StopwatchEngine
{
    private readonly IClock _clock;
    private readonly object _sync = new();
    private StopwatchState _state = StopwatchState.Reset;
    private TimeSpan _accumulated = TimeSpan.Zero;
    private DateTimeOffset? _runStartedUtc;
    private readonly List<StopwatchLap> _laps = new();

    public event EventHandler? StateChanged;

    public StopwatchEngine(IClock? clock = null)
    {
        _clock = clock ?? SystemClock.Instance;
    }

    public StopwatchState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public TimeSpan Elapsed
    {
        get
        {
            lock (_sync)
            {
                return ComputeElapsedUnlocked(_clock.UtcNow);
            }
        }
    }

    public IReadOnlyList<StopwatchLap> Laps
    {
        get
        {
            lock (_sync)
            {
                return _laps.Select(l => l.Clone()).ToList();
            }
        }
    }

    public int? FastestLapIndex
    {
        get
        {
            lock (_sync)
            {
                if (_laps.Count < 2)
                {
                    return null;
                }

                return _laps.OrderBy(l => l.LapDuration).ThenBy(l => l.Index).First().Index;
            }
        }
    }

    public int? SlowestLapIndex
    {
        get
        {
            lock (_sync)
            {
                if (_laps.Count < 2)
                {
                    return null;
                }

                return _laps.OrderByDescending(l => l.LapDuration).ThenBy(l => l.Index).First().Index;
            }
        }
    }

    public void LoadFrom(StopwatchSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_sync)
        {
            _state = snapshot.State;
            _accumulated = snapshot.AccumulatedElapsed < TimeSpan.Zero ? TimeSpan.Zero : snapshot.AccumulatedElapsed;
            _runStartedUtc = _state == StopwatchState.Running ? snapshot.RunStartedUtc ?? _clock.UtcNow : null;
            _laps.Clear();
            foreach (var lap in snapshot.Laps.OrderBy(l => l.Index))
            {
                _laps.Add(lap.Clone());
            }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public StopwatchSnapshot Snapshot()
    {
        lock (_sync)
        {
            return new StopwatchSnapshot
            {
                State = _state,
                AccumulatedElapsed = _accumulated,
                RunStartedUtc = _runStartedUtc,
                Laps = _laps.Select(l => l.Clone()).ToList(),
            };
        }
    }

    public void Start()
    {
        var now = _clock.UtcNow;
        var changed = false;
        lock (_sync)
        {
            if (_state != StopwatchState.Running)
            {
                _state = StopwatchState.Running;
                _runStartedUtc = now;
                changed = true;
            }
        }

        if (changed)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Pause()
    {
        var now = _clock.UtcNow;
        var changed = false;
        lock (_sync)
        {
            if (_state == StopwatchState.Running)
            {
                _accumulated = ComputeElapsedUnlocked(now);
                _runStartedUtc = null;
                _state = StopwatchState.Paused;
                changed = true;
            }
        }

        if (changed)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Toggle()
    {
        if (State == StopwatchState.Running)
        {
            Pause();
        }
        else
        {
            Start();
        }
    }

    public void Reset()
    {
        lock (_sync)
        {
            _state = StopwatchState.Reset;
            _accumulated = TimeSpan.Zero;
            _runStartedUtc = null;
            _laps.Clear();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public StopwatchLap? RecordLap()
    {
        var now = _clock.UtcNow;
        StopwatchLap created;
        lock (_sync)
        {
            if (_state == StopwatchState.Reset)
            {
                return null;
            }

            var total = ComputeElapsedUnlocked(now);
            var previous = _laps.Count > 0 ? _laps[^1] : null;
            var lapDuration = previous is null ? total : total - previous.TotalDuration;
            if (lapDuration < TimeSpan.Zero)
            {
                lapDuration = TimeSpan.Zero;
            }

            TimeSpan? delta = previous is null ? null : lapDuration - previous.LapDuration;
            var lap = new StopwatchLap
            {
                Index = _laps.Count + 1,
                LapDuration = lapDuration,
                TotalDuration = total,
                DeltaFromPrevious = delta,
                TimestampUtc = now,
            };
            _laps.Add(lap);
            created = lap.Clone();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return created;
    }

    private TimeSpan ComputeElapsedUnlocked(DateTimeOffset nowUtc)
    {
        if (_state == StopwatchState.Running && _runStartedUtc.HasValue)
        {
            var running = nowUtc - _runStartedUtc.Value;
            return running > TimeSpan.Zero ? _accumulated + running : _accumulated;
        }

        return _accumulated;
    }
}
