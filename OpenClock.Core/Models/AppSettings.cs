namespace OpenClock.Core.Models;

public enum AppThemePreference
{
    System = 0,
    Dark = 1,
    Light = 2,
}

public sealed class WindowBounds
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; } = 1120;
    public int Height { get; set; } = 740;
    public bool IsMaximized { get; set; }
    public bool HasPosition { get; set; }

    public WindowBounds Clone() => new()
    {
        X = X,
        Y = Y,
        Width = Width,
        Height = Height,
        IsMaximized = IsMaximized,
        HasPosition = HasPosition,
    };
}

public sealed class AppSettings
{
    public AppThemePreference Theme { get; set; } = AppThemePreference.System;
    public string DefaultTimerSoundId { get; set; } = SoundCatalog.DefaultTimerSoundId;
    public string DefaultAlarmSoundId { get; set; } = SoundCatalog.DefaultAlarmSoundId;
    public string DefaultFocusSoundId { get; set; } = SoundCatalog.DefaultFocusSoundId;
    public int DefaultSnoozeMinutes { get; set; } = 10;
    public bool Use24HourFormat { get; set; }
    public bool NotificationsEnabled { get; set; } = true;
    public bool SoundEnabled { get; set; } = true;
    public string SelectedNavTag { get; set; } = "focus";
    public WindowBounds MainWindowBounds { get; set; } = new();
    public WindowBounds CompactOverlayBounds { get; set; } = new()
    {
        Width = 340,
        Height = 200,
    };

    public AppSettings Clone() => new()
    {
        Theme = Theme,
        DefaultTimerSoundId = DefaultTimerSoundId,
        DefaultAlarmSoundId = DefaultAlarmSoundId,
        DefaultFocusSoundId = DefaultFocusSoundId,
        DefaultSnoozeMinutes = DefaultSnoozeMinutes,
        Use24HourFormat = Use24HourFormat,
        NotificationsEnabled = NotificationsEnabled,
        SoundEnabled = SoundEnabled,
        SelectedNavTag = SelectedNavTag,
        MainWindowBounds = MainWindowBounds.Clone(),
        CompactOverlayBounds = CompactOverlayBounds.Clone(),
    };
}
