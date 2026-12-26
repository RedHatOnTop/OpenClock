namespace OpenClock.Core.Formatting;

public static class TimeFormatter
{
    public static string FormatDurationTabular(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
        {
            duration = TimeSpan.Zero;
        }

        var totalHours = (int)duration.TotalHours;
        return $"{totalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}";
    }

    public static string FormatDurationCompact(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
        {
            duration = TimeSpan.Zero;
        }

        var totalHours = (int)duration.TotalHours;
        if (totalHours > 0)
        {
            return $"{totalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}";
        }

        return $"{duration.Minutes:00}:{duration.Seconds:00}";
    }

    public static string FormatStopwatch(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        var totalHours = (int)elapsed.TotalHours;
        var centiseconds = elapsed.Milliseconds / 10;
        return $"{totalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}.{centiseconds:00}";
    }

    public static string FormatDelta(TimeSpan delta)
    {
        var sign = delta >= TimeSpan.Zero ? "+" : "-";
        var abs = delta.Duration();
        var centiseconds = abs.Milliseconds / 10;
        if (abs.TotalHours >= 1)
        {
            return $"{sign}{(int)abs.TotalHours:00}:{abs.Minutes:00}:{abs.Seconds:00}.{centiseconds:00}";
        }

        return $"{sign}{abs.Minutes:00}:{abs.Seconds:00}.{centiseconds:00}";
    }

    public static string FormatClockTimeKo(int hour24, int minute, bool use24Hour = false)
    {
        hour24 = Math.Clamp(hour24, 0, 23);
        minute = Math.Clamp(minute, 0, 59);
        if (use24Hour)
        {
            return $"{hour24:00}:{minute:00}";
        }

        var meridiem = hour24 < 12 ? "오전" : "오후";
        var hour12 = hour24 % 12;
        if (hour12 == 0)
        {
            hour12 = 12;
        }

        return $"{meridiem} {hour12}:{minute:00}";
    }

    public static string DayOfWeekShortKo(DayOfWeek day) => day switch
    {
        DayOfWeek.Sunday => "일",
        DayOfWeek.Monday => "월",
        DayOfWeek.Tuesday => "화",
        DayOfWeek.Wednesday => "수",
        DayOfWeek.Thursday => "목",
        DayOfWeek.Friday => "금",
        DayOfWeek.Saturday => "토",
        _ => string.Empty,
    };

    public static string FormatRepeatDaysKo(IReadOnlyCollection<DayOfWeek> days)
    {
        if (days.Count == 0)
        {
            return "한 번";
        }

        if (days.Count == 7)
        {
            return "매일";
        }

        var set = new HashSet<DayOfWeek>(days);
        var weekdays = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
        if (set.Count == 5 && weekdays.All(set.Contains))
        {
            return "평일";
        }

        if (set.Count == 2 && set.Contains(DayOfWeek.Saturday) && set.Contains(DayOfWeek.Sunday))
        {
            return "주말";
        }

        var ordered = new[]
        {
            DayOfWeek.Sunday,
            DayOfWeek.Monday,
            DayOfWeek.Tuesday,
            DayOfWeek.Wednesday,
            DayOfWeek.Thursday,
            DayOfWeek.Friday,
            DayOfWeek.Saturday,
        };

        return string.Join(", ", ordered.Where(set.Contains).Select(DayOfWeekShortKo));
    }
}
