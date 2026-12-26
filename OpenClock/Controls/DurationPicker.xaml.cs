using Microsoft.UI.Xaml.Controls;

namespace OpenClock.Controls;

/// <summary>
/// Clean-room HH:MM:SS picker backed by three LoopingPickers.
/// GetCurrentDuration() always reads the live displayed picker text directly.
/// </summary>
public sealed partial class DurationPicker : UserControl
{
    private bool _suppressEvent;

    public event EventHandler<TimeSpan>? DurationChanged;

    public DurationPicker()
    {
        InitializeComponent();
        HoursPicker.SetNumericRange(0, 99, "00", isLooping: true);
        MinutesPicker.SetNumericRange(0, 59, "00", isLooping: true);
        SecondsPicker.SetNumericRange(0, 59, "00", isLooping: true);
    }

    public void SetDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
        {
            duration = TimeSpan.Zero;
        }

        var hours = Math.Clamp((int)duration.TotalHours, 0, 99);
        var minutes = Math.Clamp(duration.Minutes, 0, 59);
        var seconds = Math.Clamp(duration.Seconds, 0, 59);

        _suppressEvent = true;
        try
        {
            HoursPicker.SetNumericValue(hours, raiseEvent: false);
            MinutesPicker.SetNumericValue(minutes, raiseEvent: false);
            SecondsPicker.SetNumericValue(seconds, raiseEvent: false);
        }
        finally
        {
            _suppressEvent = false;
        }
    }

    /// <summary>
    /// Always reads the live displayed values directly from the three picker TextBlocks.
    /// </summary>
    public TimeSpan GetCurrentDuration()
    {
        var h = Math.Clamp(HoursPicker.GetCurrentNumericValue(), 0, 99);
        var m = Math.Clamp(MinutesPicker.GetCurrentNumericValue(), 0, 59);
        var s = Math.Clamp(SecondsPicker.GetCurrentNumericValue(), 0, 59);
        return new TimeSpan(h, m, s);
    }

    private void OnPartChanged(object? sender, string value)
    {
        if (!_suppressEvent)
        {
            DurationChanged?.Invoke(this, GetCurrentDuration());
        }
    }
}
