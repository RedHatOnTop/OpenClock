using System.Text.Json.Serialization;

namespace OpenClock.Core.Models;

public sealed class AlarmItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "알람";
    public int Hour24 { get; set; } = 7;
    public int Minute { get; set; }
    public List<DayOfWeek> RepeatDays { get; set; } = new();
    public bool IsEnabled { get; set; } = true;
    public string SoundId { get; set; } = SoundCatalog.DefaultAlarmSoundId;
    public int SnoozeMinutes { get; set; } = 10;
    public DateTimeOffset? SnoozedUntilUtc { get; set; }
    public string? LastTriggeredMinuteKey { get; set; }
    public int SortOrder { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    [JsonIgnore]
    public bool IsRepeating => RepeatDays.Count > 0;

    [JsonIgnore]
    public TimeSpan TimeOfDay => new(Math.Clamp(Hour24, 0, 23), Math.Clamp(Minute, 0, 59), 0);

    public bool HasDay(DayOfWeek day) => RepeatDays.Contains(day);

    public void SetDay(DayOfWeek day, bool enabled)
    {
        if (enabled)
        {
            if (!RepeatDays.Contains(day))
            {
                RepeatDays.Add(day);
            }
        }
        else
        {
            RepeatDays.RemoveAll(d => d == day);
        }
    }

    public AlarmItem Clone() => new()
    {
        Id = Id,
        Name = Name,
        Hour24 = Hour24,
        Minute = Minute,
        RepeatDays = new List<DayOfWeek>(RepeatDays),
        IsEnabled = IsEnabled,
        SoundId = SoundId,
        SnoozeMinutes = SnoozeMinutes,
        SnoozedUntilUtc = SnoozedUntilUtc,
        LastTriggeredMinuteKey = LastTriggeredMinuteKey,
        SortOrder = SortOrder,
        CreatedAtUtc = CreatedAtUtc,
        UpdatedAtUtc = UpdatedAtUtc,
    };
}
