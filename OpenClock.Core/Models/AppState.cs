namespace OpenClock.Core.Models;

public sealed class AppState
{
    public int SchemaVersion { get; set; } = 1;
    public DateTimeOffset SavedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<TimerItem> Timers { get; set; } = new();
    public List<AlarmItem> Alarms { get; set; } = new();
    public StopwatchSnapshot Stopwatch { get; set; } = new();
    public List<WorldCity> WorldCities { get; set; } = new();
    public FocusState Focus { get; set; } = new();
    public List<TaskItem> Tasks { get; set; } = new();
    public AppSettings Settings { get; set; } = new();

    public static AppState CreateDefault() => new()
    {
        SchemaVersion = 1,
        SavedAtUtc = DateTimeOffset.UtcNow,
        Timers = new List<TimerItem>(),
        Alarms = new List<AlarmItem>(),
        Stopwatch = new StopwatchSnapshot(),
        WorldCities = new List<WorldCity>
        {
            new()
            {
                DisplayName = "서울",
                EnglishName = "Seoul",
                CountryName = "대한민국",
                TimeZoneId = "Korea Standard Time",
                Latitude = 37.5665,
                Longitude = 126.9780,
                IsPinned = true,
                SortOrder = 0,
            }
        },
        Focus = new FocusState(),
        Tasks = new List<TaskItem>(),
        Settings = new AppSettings(),
    };
}
