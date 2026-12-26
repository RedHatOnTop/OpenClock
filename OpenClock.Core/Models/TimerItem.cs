using System.Text.Json.Serialization;

namespace OpenClock.Core.Models;

public enum TimerStatus
{
    Idle = 0,
    Running = 1,
    Paused = 2,
    Completed = 3,
}

public sealed class TimerItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "타이머";
    public TimeSpan Duration { get; set; } = TimeSpan.FromMinutes(1);
    public TimeSpan Remaining { get; set; } = TimeSpan.FromMinutes(1);
    public TimerStatus Status { get; set; } = TimerStatus.Idle;
    public DateTimeOffset? TargetEndTimeUtc { get; set; }
    public string SoundId { get; set; } = SoundCatalog.DefaultTimerSoundId;
    public int SortOrder { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    [JsonIgnore]
    public double Progress
    {
        get
        {
            if (Duration <= TimeSpan.Zero)
            {
                return Status == TimerStatus.Completed ? 0.0 : 1.0;
            }

            var ratio = Remaining.TotalMilliseconds / Duration.TotalMilliseconds;
            return Math.Clamp(ratio, 0.0, 1.0);
        }
    }

    public TimerItem Clone() => new()
    {
        Id = Id,
        Name = Name,
        Duration = Duration,
        Remaining = Remaining,
        Status = Status,
        TargetEndTimeUtc = TargetEndTimeUtc,
        SoundId = SoundId,
        SortOrder = SortOrder,
        CreatedAtUtc = CreatedAtUtc,
        UpdatedAtUtc = UpdatedAtUtc,
    };
}
