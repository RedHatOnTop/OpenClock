using OpenClock.Core.Models;
using OpenClock.Core.Time;

namespace OpenClock.Core.Services;

public sealed record AlarmTriggeredEventArgs(AlarmItem Alarm, bool IsSnooze, DateTimeOffset TriggeredAtLocal);

public sealed class AlarmScheduler
{
    private readonly IClock _clock;
    private readonly object _sync = new();
    private readonly List<AlarmItem> _alarms = new();

    public event EventHandler? StateChanged;
    public event EventHandler<AlarmTriggeredEventArgs>? AlarmTriggered;

    public AlarmScheduler(IClock? clock = null)
    {
        _clock = clock ?? SystemClock.Instance;
    }

    public IReadOnlyList<AlarmItem> Items
    {
        get
        {
            lock (_sync)
            {
                return _alarms
                    .OrderBy(a => a.Hour24)
                    .ThenBy(a => a.Minute)
                    .ThenBy(a => a.SortOrder)
                    .Select(a => a.Clone())
                    .ToList();
            }
        }
    }

    public void LoadFrom(IEnumerable<AlarmItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        lock (_sync)
        {
            _alarms.Clear();
            foreach (var item in items)
            {
                var clone = item.Clone();
                clone.Hour24 = Math.Clamp(clone.Hour24, 0, 23);
                clone.Minute = Math.Clamp(clone.Minute, 0, 59);
                clone.SnoozeMinutes = Math.Clamp(clone.SnoozeMinutes <= 0 ? 10 : clone.SnoozeMinutes, 1, 120);
                clone.SoundId = SoundCatalog.NormalizeId(clone.SoundId, SoundCatalog.DefaultAlarmSoundId);
                clone.RepeatDays = clone.RepeatDays.Distinct().ToList();
                _alarms.Add(clone);
            }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public List<AlarmItem> Snapshot()
    {
        lock (_sync)
        {
            return _alarms.Select(a => a.Clone()).ToList();
        }
    }

    public AlarmItem? GetById(Guid id)
    {
        lock (_sync)
        {
            return _alarms.FirstOrDefault(a => a.Id == id)?.Clone();
        }
    }

    public AlarmItem AddAlarm(
        string name,
        int hour24,
        int minute,
        IEnumerable<DayOfWeek>? repeatDays = null,
        string? soundId = null,
        int snoozeMinutes = 10,
        bool isEnabled = true)
    {
        var now = _clock.UtcNow;
        AlarmItem created;
        lock (_sync)
        {
            var nextOrder = _alarms.Count == 0 ? 0 : _alarms.Max(a => a.SortOrder) + 1;
            var item = new AlarmItem
            {
                Id = Guid.NewGuid(),
                Name = string.IsNullOrWhiteSpace(name) ? "알람" : name.Trim(),
                Hour24 = Math.Clamp(hour24, 0, 23),
                Minute = Math.Clamp(minute, 0, 59),
                RepeatDays = repeatDays?.Distinct().ToList() ?? new List<DayOfWeek>(),
                IsEnabled = isEnabled,
                SoundId = SoundCatalog.NormalizeId(soundId, SoundCatalog.DefaultAlarmSoundId),
                SnoozeMinutes = Math.Clamp(snoozeMinutes, 1, 120),
                SortOrder = nextOrder,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
            };
            _alarms.Add(item);
            created = item.Clone();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return created;
    }

    public AlarmItem? UpdateAlarm(
        Guid id,
        string name,
        int hour24,
        int minute,
        IEnumerable<DayOfWeek>? repeatDays = null,
        string? soundId = null,
        int snoozeMinutes = 10,
        bool? isEnabled = null)
    {
        var now = _clock.UtcNow;
        AlarmItem? updated;
        lock (_sync)
        {
            var item = _alarms.FirstOrDefault(a => a.Id == id);
            if (item is null)
            {
                return null;
            }

            item.Name = string.IsNullOrWhiteSpace(name) ? "알람" : name.Trim();
            item.Hour24 = Math.Clamp(hour24, 0, 23);
            item.Minute = Math.Clamp(minute, 0, 59);
            item.RepeatDays = repeatDays?.Distinct().ToList() ?? new List<DayOfWeek>();
            if (!string.IsNullOrWhiteSpace(soundId))
            {
                item.SoundId = SoundCatalog.NormalizeId(soundId, item.SoundId);
            }

            item.SnoozeMinutes = Math.Clamp(snoozeMinutes, 1, 120);
            if (isEnabled.HasValue)
            {
                item.IsEnabled = isEnabled.Value;
            }

            // Reset transient snooze/trigger guard so edited alarm triggers cleanly on its new schedule.
            item.SnoozedUntilUtc = null;
            item.LastTriggeredMinuteKey = null;
            item.UpdatedAtUtc = now;
            updated = item.Clone();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public bool DeleteAlarm(Guid id)
    {
        bool removed;
        lock (_sync)
        {
            removed = _alarms.RemoveAll(a => a.Id == id) > 0;
        }

        if (removed)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        return removed;
    }

    public AlarmItem? SetEnabled(Guid id, bool enabled)
    {
        var now = _clock.UtcNow;
        AlarmItem? updated;
        lock (_sync)
        {
            var item = _alarms.FirstOrDefault(a => a.Id == id);
            if (item is null)
            {
                return null;
            }

            item.IsEnabled = enabled;
            if (!enabled)
            {
                item.SnoozedUntilUtc = null;
            }
            else
            {
                item.LastTriggeredMinuteKey = null;
            }

            item.UpdatedAtUtc = now;
            updated = item.Clone();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public AlarmItem? Snooze(Guid id, TimeSpan? overrideDuration = null)
    {
        var now = _clock.UtcNow;
        AlarmItem? updated;
        lock (_sync)
        {
            var item = _alarms.FirstOrDefault(a => a.Id == id);
            if (item is null)
            {
                return null;
            }

            var duration = overrideDuration ?? TimeSpan.FromMinutes(Math.Clamp(item.SnoozeMinutes, 1, 120));
            if (duration <= TimeSpan.Zero)
            {
                duration = TimeSpan.FromMinutes(1);
            }

            item.IsEnabled = true;
            item.SnoozedUntilUtc = now + duration;
            item.UpdatedAtUtc = now;
            updated = item.Clone();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public AlarmItem? Dismiss(Guid id)
    {
        var now = _clock.UtcNow;
        AlarmItem? updated;
        lock (_sync)
        {
            var item = _alarms.FirstOrDefault(a => a.Id == id);
            if (item is null)
            {
                return null;
            }

            item.SnoozedUntilUtc = null;
            if (!item.IsRepeating)
            {
                item.IsEnabled = false;
            }

            item.UpdatedAtUtc = now;
            updated = item.Clone();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public DateTimeOffset? ComputeNextTriggerLocal(AlarmItem alarm, DateTimeOffset? nowLocalOverride = null)
    {
        ArgumentNullException.ThrowIfNull(alarm);
        if (!alarm.IsEnabled)
        {
            return null;
        }

        var tz = _clock.LocalTimeZone;
        var nowLocal = nowLocalOverride ?? _clock.LocalNow;
        var nowUtc = nowLocal.ToUniversalTime();

        if (alarm.SnoozedUntilUtc.HasValue && alarm.SnoozedUntilUtc.Value > nowUtc)
        {
            return TimeZoneInfo.ConvertTime(alarm.SnoozedUntilUtc.Value, tz);
        }

        var repeatSet = alarm.RepeatDays.Count > 0 ? new HashSet<DayOfWeek>(alarm.RepeatDays) : null;
        var hour = Math.Clamp(alarm.Hour24, 0, 23);
        var minute = Math.Clamp(alarm.Minute, 0, 59);

        for (var dayOffset = 0; dayOffset <= 7; dayOffset++)
        {
            var date = nowLocal.Date.AddDays(dayOffset);
            if (repeatSet is not null && !repeatSet.Contains(date.DayOfWeek))
            {
                continue;
            }

            var candidate = CreateLocalDateTimeOffset(date, hour, minute, tz);
            if (candidate > nowLocal)
            {
                return candidate;
            }
        }

        return null;
    }

    public string FormatTimeUntilTriggerKo(AlarmItem alarm, DateTimeOffset? nowLocalOverride = null)
    {
        var nowLocal = nowLocalOverride ?? _clock.LocalNow;
        var next = ComputeNextTriggerLocal(alarm, nowLocal);
        if (next is null)
        {
            return "꺼짐";
        }

        var delta = next.Value - nowLocal;
        if (delta.TotalSeconds <= 60)
        {
            return "1분 이내";
        }

        var totalMinutes = (int)Math.Ceiling(delta.TotalMinutes);
        var days = totalMinutes / (24 * 60);
        var hours = (totalMinutes % (24 * 60)) / 60;
        var minutes = totalMinutes % 60;

        if (days > 0)
        {
            return hours > 0 ? $"{days}일 {hours}시간 후" : $"{days}일 후";
        }

        if (hours > 0)
        {
            return minutes > 0 ? $"{hours}시간 {minutes}분 후" : $"{hours}시간 후";
        }

        return $"{minutes}분 후";
    }

    public IReadOnlyList<AlarmTriggeredEventArgs> CheckDueAlarms()
    {
        var nowUtc = _clock.UtcNow;
        var nowLocal = _clock.LocalNow;
        var minuteKey = FormatMinuteKey(nowLocal);
        List<AlarmTriggeredEventArgs>? triggered = null;
        var changed = false;

        lock (_sync)
        {
            foreach (var item in _alarms)
            {
                if (!item.IsEnabled)
                {
                    continue;
                }

                // 1) Check active snooze expiration first.
                if (item.SnoozedUntilUtc.HasValue)
                {
                    if (nowUtc >= item.SnoozedUntilUtc.Value)
                    {
                        item.SnoozedUntilUtc = null;
                        item.LastTriggeredMinuteKey = minuteKey;
                        if (!item.IsRepeating)
                        {
                            item.IsEnabled = false;
                        }

                        item.UpdatedAtUtc = nowUtc;
                        triggered ??= new List<AlarmTriggeredEventArgs>();
                        triggered.Add(new AlarmTriggeredEventArgs(item.Clone(), IsSnooze: true, nowLocal));
                        changed = true;
                    }

                    continue;
                }

                // 2) Check scheduled wall-clock trigger (one trigger per minute).
                if (item.LastTriggeredMinuteKey == minuteKey)
                {
                    continue;
                }

                if (item.IsRepeating && !item.RepeatDays.Contains(nowLocal.DayOfWeek))
                {
                    continue;
                }

                if (nowLocal.Hour == item.Hour24 && nowLocal.Minute == item.Minute)
                {
                    item.LastTriggeredMinuteKey = minuteKey;
                    if (!item.IsRepeating)
                    {
                        item.IsEnabled = false;
                    }

                    item.UpdatedAtUtc = nowUtc;
                    triggered ??= new List<AlarmTriggeredEventArgs>();
                    triggered.Add(new AlarmTriggeredEventArgs(item.Clone(), IsSnooze: false, nowLocal));
                    changed = true;
                }
            }
        }

        if (changed)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
            if (triggered is not null)
            {
                foreach (var evt in triggered)
                {
                    AlarmTriggered?.Invoke(this, evt);
                }
            }
        }

        return triggered ?? (IReadOnlyList<AlarmTriggeredEventArgs>)Array.Empty<AlarmTriggeredEventArgs>();
    }

    private static string FormatMinuteKey(DateTimeOffset local) => local.ToString("yyyy-MM-ddTHH:mm");

    private static DateTimeOffset CreateLocalDateTimeOffset(DateTime date, int hour, int minute, TimeZoneInfo tz)
    {
        var unspecified = DateTime.SpecifyKind(
            new DateTime(date.Year, date.Month, date.Day, hour, minute, 0),
            DateTimeKind.Unspecified);

        // If local wall time falls into a spring-forward DST gap, shift forward to the first valid local instant.
        if (tz.IsInvalidTime(unspecified))
        {
            for (var add = 1; add <= 180; add++)
            {
                var probe = unspecified.AddMinutes(add);
                if (!tz.IsInvalidTime(probe))
                {
                    return new DateTimeOffset(probe, tz.GetUtcOffset(probe));
                }
            }
        }

        var offset = tz.IsAmbiguousTime(unspecified)
            ? tz.GetAmbiguousTimeOffsets(unspecified).Max() // First occurrence (DST before fallback).
            : tz.GetUtcOffset(unspecified);

        return new DateTimeOffset(unspecified, offset);
    }
}
