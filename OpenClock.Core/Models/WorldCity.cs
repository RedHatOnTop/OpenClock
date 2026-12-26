namespace OpenClock.Core.Models;

public enum DaylightPhase
{
    Night = 0,
    Dawn = 1,
    Day = 2,
    Dusk = 3,
}

public sealed class WorldCity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string DisplayName { get; set; } = string.Empty;
    public string EnglishName { get; set; } = string.Empty;
    public string CountryName { get; set; } = string.Empty;
    public string TimeZoneId { get; set; } = TimeZoneInfo.Local.Id;
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public bool IsPinned { get; set; }
    public int SortOrder { get; set; }

    public WorldCity Clone() => new()
    {
        Id = Id,
        DisplayName = DisplayName,
        EnglishName = EnglishName,
        CountryName = CountryName,
        TimeZoneId = TimeZoneId,
        Latitude = Latitude,
        Longitude = Longitude,
        IsPinned = IsPinned,
        SortOrder = SortOrder,
    };
}

public sealed record CityTimeInfo(
    WorldCity City,
    DateTimeOffset ReferenceLocalTime,
    DateTimeOffset CityLocalTime,
    TimeSpan UtcOffset,
    TimeSpan OffsetFromLocal,
    int DayDeltaFromLocal,
    string DayDeltaLabelKo,
    string OffsetLabelKo,
    bool IsDaytime,
    DaylightPhase DaylightPhase,
    bool IsSameTimeZoneAsLocal);
