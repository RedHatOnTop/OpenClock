using OpenClock.Core.Models;
using OpenClock.Core.Time;

namespace OpenClock.Core.Services;

public sealed class TimerEngine
{
    private readonly IClock _clock;
    private readonly object _sync = new();
    private readonly List<TimerItem> _timers = new();

    public event EventHandler? StateChanged;
    public event EventHandler<TimerItem>? TimerCompleted;

    public TimerEngine(IClock? clock = null)
    {
        _clock = clock ?? SystemClock.Instance;
    }

    public IReadOnlyList<TimerItem> Items
    {
        get
        {
            lock (_sync)
            {
                return _timers.OrderBy(t => t.SortOrder).ThenBy(t => t.CreatedAtUtc).Select(t => t.Clone()).ToList();
            }
        }
    }

    public void LoadFrom(IEnumerable<TimerItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        lock (_sync)
        {
            _timers.Clear();
            foreach (var item in items.OrderBy(t => t.SortOrder).ThenBy(t => t.CreatedAtUtc))
            {
                var clone = item.Clone();
                clone.Duration = SanitizeDuration(clone.Duration);
                clone.SoundId = SoundCatalog.NormalizeId(clone.SoundId, SoundCatalog.DefaultTimerSoundId);
                if (clone.Status == TimerStatus.Running && clone.TargetEndTimeUtc.HasValue)
                {
                    var live = clone.TargetEndTimeUtc.Value - _clock.UtcNow;
                    if (live <= TimeSpan.Zero)
                    {
                        clone.Remaining = TimeSpan.Zero;
                        clone.Status = TimerStatus.Completed;
                        clone.TargetEndTimeUtc = null;
                    }
                    else
                    {
                        clone.Remaining = live;
                    }
                }
                else if (clone.Status == TimerStatus.Running)
                {
                    clone.TargetEndTimeUtc = _clock.UtcNow + (clone.Remaining > TimeSpan.Zero ? clone.Remaining : clone.Duration);
                }

                _timers.Add(clone);
            }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public List<TimerItem> Snapshot()
    {
        lock (_sync)
        {
            return _timers.OrderBy(t => t.SortOrder).ThenBy(t => t.CreatedAtUtc).Select(t => t.Clone()).ToList();
        }
    }

    public TimerItem? GetById(Guid id)
    {
        lock (_sync)
        {
            return _timers.FirstOrDefault(t => t.Id == id)?.Clone();
        }
    }

    public TimerItem AddTimer(string name, TimeSpan duration, string? soundId = null, bool autoStart = false)
    {
        var now = _clock.UtcNow;
        var sanitized = SanitizeDuration(duration);
        TimerItem created;
        lock (_sync)
        {
            var nextOrder = _timers.Count == 0 ? 0 : _timers.Max(t => t.SortOrder) + 1;
            var item = new TimerItem
            {
                Id = Guid.NewGuid(),
                Name = string.IsNullOrWhiteSpace(name) ? "타이머" : name.Trim(),
                Duration = sanitized,
                Remaining = sanitized,
                Status = autoStart ? TimerStatus.Running : TimerStatus.Idle,
                TargetEndTimeUtc = autoStart ? now + sanitized : null,
                SoundId = SoundCatalog.NormalizeId(soundId, SoundCatalog.DefaultTimerSoundId),
                SortOrder = nextOrder,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
            };
            _timers.Add(item);
            created = item.Clone();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return created;
    }

    public TimerItem? UpdateTimer(Guid id, string name, TimeSpan duration, string? soundId = null, bool resetRemaining = true)
    {
        var now = _clock.UtcNow;
        var sanitized = SanitizeDuration(duration);
        TimerItem? updated;
        lock (_sync)
        {
            var item = _timers.FirstOrDefault(t => t.Id == id);
            if (item is null)
            {
                return null;
            }

            item.Name = string.IsNullOrWhiteSpace(name) ? "타이머" : name.Trim();
            item.Duration = sanitized;
            if (!string.IsNullOrWhiteSpace(soundId))
            {
                item.SoundId = SoundCatalog.NormalizeId(soundId, item.SoundId);
            }

            if (resetRemaining)
            {
                item.Remaining = sanitized;
                item.Status = TimerStatus.Idle;
                item.TargetEndTimeUtc = null;
            }
            else if (item.Status == TimerStatus.Running && item.TargetEndTimeUtc.HasValue)
            {
                var remaining = item.TargetEndTimeUtc.Value - now;
                if (remaining > sanitized)
                {
                    item.Remaining = sanitized;
                    item.TargetEndTimeUtc = now + sanitized;
                }
            }
            else if (item.Remaining > sanitized)
            {
                item.Remaining = sanitized;
            }

            item.UpdatedAtUtc = now;
            updated = item.Clone();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public bool DeleteTimer(Guid id)
    {
        bool removed;
        lock (_sync)
        {
            removed = _timers.RemoveAll(t => t.Id == id) > 0;
        }

        if (removed)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        return removed;
    }

    public TimerItem? Start(Guid id)
    {
        var now = _clock.UtcNow;
        TimerItem? updated;
        lock (_sync)
        {
            var item = _timers.FirstOrDefault(t => t.Id == id);
            if (item is null)
            {
                return null;
            }

            if (item.Status == TimerStatus.Running)
            {
                return item.Clone();
            }

            if (item.Status == TimerStatus.Completed || item.Remaining <= TimeSpan.Zero)
            {
                item.Remaining = SanitizeDuration(item.Duration);
            }

            item.Status = TimerStatus.Running;
            item.TargetEndTimeUtc = now + item.Remaining;
            item.UpdatedAtUtc = now;
            updated = item.Clone();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public TimerItem? Pause(Guid id)
    {
        var now = _clock.UtcNow;
        TimerItem? updated;
        lock (_sync)
        {
            var item = _timers.FirstOrDefault(t => t.Id == id);
            if (item is null)
            {
                return null;
            }

            if (item.Status != TimerStatus.Running)
            {
                return item.Clone();
            }

            var remaining = item.TargetEndTimeUtc.HasValue
                ? item.TargetEndTimeUtc.Value - now
                : item.Remaining;

            if (remaining <= TimeSpan.Zero)
            {
                item.Remaining = TimeSpan.Zero;
                item.Status = TimerStatus.Completed;
                item.TargetEndTimeUtc = null;
            }
            else
            {
                item.Remaining = remaining;
                item.Status = TimerStatus.Paused;
                item.TargetEndTimeUtc = null;
            }

            item.UpdatedAtUtc = now;
            updated = item.Clone();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public TimerItem? Reset(Guid id)
    {
        var now = _clock.UtcNow;
        TimerItem? updated;
        lock (_sync)
        {
            var item = _timers.FirstOrDefault(t => t.Id == id);
            if (item is null)
            {
                return null;
            }

            item.Remaining = SanitizeDuration(item.Duration);
            item.Status = TimerStatus.Idle;
            item.TargetEndTimeUtc = null;
            item.UpdatedAtUtc = now;
            updated = item.Clone();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public TimerItem? AddOneMinute(Guid id)
    {
        var oneMinute = TimeSpan.FromMinutes(1);
        var now = _clock.UtcNow;
        TimerItem? updated;
        lock (_sync)
        {
            var item = _timers.FirstOrDefault(t => t.Id == id);
            if (item is null)
            {
                return null;
            }

            if (item.Status == TimerStatus.Completed)
            {
                item.Remaining = oneMinute;
                item.Status = TimerStatus.Running;
                item.TargetEndTimeUtc = now + oneMinute;
            }
            else if (item.Status == TimerStatus.Running)
            {
                var current = item.TargetEndTimeUtc.HasValue
                    ? item.TargetEndTimeUtc.Value - now
                    : item.Remaining;
                if (current < TimeSpan.Zero)
                {
                    current = TimeSpan.Zero;
                }

                item.Remaining = current + oneMinute;
                item.TargetEndTimeUtc = now + item.Remaining;
            }
            else
            {
                item.Remaining += oneMinute;
            }

            item.UpdatedAtUtc = now;
            updated = item.Clone();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public TimerItem? DismissCompleted(Guid id) => Reset(id);

    public TimeSpan GetDisplayRemaining(TimerItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Status == TimerStatus.Running && item.TargetEndTimeUtc.HasValue)
        {
            var remaining = item.TargetEndTimeUtc.Value - _clock.UtcNow;
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }

        return item.Remaining > TimeSpan.Zero ? item.Remaining : TimeSpan.Zero;
    }

    public TimeSpan GetDisplayRemaining(Guid id)
    {
        lock (_sync)
        {
            var item = _timers.FirstOrDefault(t => t.Id == id);
            return item is null ? TimeSpan.Zero : GetDisplayRemaining(item);
        }
    }

    public IReadOnlyList<TimerItem> Tick()
    {
        var now = _clock.UtcNow;
        List<TimerItem>? completedNow = null;
        var changed = false;

        lock (_sync)
        {
            foreach (var item in _timers)
            {
                if (item.Status != TimerStatus.Running || !item.TargetEndTimeUtc.HasValue)
                {
                    continue;
                }

                var remaining = item.TargetEndTimeUtc.Value - now;
                if (remaining <= TimeSpan.Zero)
                {
                    item.Remaining = TimeSpan.Zero;
                    item.Status = TimerStatus.Completed;
                    item.TargetEndTimeUtc = null;
                    item.UpdatedAtUtc = now;
                    completedNow ??= new List<TimerItem>();
                    completedNow.Add(item.Clone());
                    changed = true;
                }
                else
                {
                    item.Remaining = remaining;
                }
            }
        }

        if (changed)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
            if (completedNow is not null)
            {
                foreach (var completed in completedNow)
                {
                    TimerCompleted?.Invoke(this, completed);
                }
            }
        }

        return completedNow ?? (IReadOnlyList<TimerItem>)Array.Empty<TimerItem>();
    }

    private static TimeSpan SanitizeDuration(TimeSpan duration)
    {
        var min = TimeSpan.FromSeconds(1);
        var max = TimeSpan.FromHours(99) + TimeSpan.FromMinutes(59) + TimeSpan.FromSeconds(59);
        if (duration < min)
        {
            return min;
        }

        if (duration > max)
        {
            return max;
        }

        return TimeSpan.FromSeconds(Math.Round(duration.TotalSeconds));
    }
}
