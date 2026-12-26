using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace OpenClock.Controls;

/// <summary>
/// Clean-room time-of-day picker supporting Korean 12-hour (오전/오후) and 24-hour formats.
/// GetCurrentTime() always reads the live displayed picker values directly.
/// </summary>
public sealed partial class TimePickerControl : UserControl
{
    private static readonly string[] MeridiemItems = { "오전", "오후" };

    private bool _use24Hour;
    private bool _suppressEvent;

    public event EventHandler<(int Hour24, int Minute)>? TimeChanged;

    public TimePickerControl()
    {
        InitializeComponent();
        ConfigurePickers(use24Hour: false);
    }

    public bool Use24HourFormat
    {
        get => _use24Hour;
        set
        {
            if (_use24Hour == value)
            {
                return;
            }

            var (h24, min) = GetCurrentTime();
            ConfigurePickers(value);
            SetTime(h24, min, value);
        }
    }

    public void SetTime(int hour24, int minute, bool? use24Hour = null)
    {
        var target24 = use24Hour ?? _use24Hour;
        if (target24 != _use24Hour)
        {
            ConfigurePickers(target24);
        }

        hour24 = Math.Clamp(hour24, 0, 23);
        minute = Math.Clamp(minute, 0, 59);

        _suppressEvent = true;
        try
        {
            if (_use24Hour)
            {
                HourPicker.SetNumericValue(hour24, raiseEvent: false);
            }
            else
            {
                var isPm = hour24 >= 12;
                var hour12 = hour24 % 12;
                if (hour12 == 0)
                {
                    hour12 = 12;
                }

                MeridiemPicker.SetSelectedValue(isPm ? "오후" : "오전", raiseEvent: false);
                HourPicker.SetNumericValue(hour12, raiseEvent: false);
            }

            MinutePicker.SetNumericValue(minute, raiseEvent: false);
        }
        finally
        {
            _suppressEvent = false;
        }
    }

    /// <summary>
    /// Always reads the live displayed picker values directly.
    /// </summary>
    public (int Hour24, int Minute) GetCurrentTime()
    {
        var minute = Math.Clamp(MinutePicker.GetCurrentNumericValue(), 0, 59);
        if (_use24Hour)
        {
            var hour24 = Math.Clamp(HourPicker.GetCurrentNumericValue(), 0, 23);
            return (hour24, minute);
        }

        var hour12 = Math.Clamp(HourPicker.GetCurrentNumericValue(), 1, 12);
        var meridiem = MeridiemPicker.GetCurrentValue();
        var isPm = string.Equals(meridiem, "오후", StringComparison.Ordinal);
        var resolvedHour24 = (hour12 % 12) + (isPm ? 12 : 0);
        return (resolvedHour24, minute);
    }

    private void ConfigurePickers(bool use24Hour)
    {
        _use24Hour = use24Hour;
        _suppressEvent = true;
        try
        {
            if (use24Hour)
            {
                MeridiemSeparator.Visibility = Visibility.Collapsed;
                MeridiemPicker.Visibility = Visibility.Collapsed;
                HourPicker.SetNumericRange(0, 23, "00", isLooping: true);
            }
            else
            {
                MeridiemSeparator.Visibility = Visibility.Visible;
                MeridiemPicker.Visibility = Visibility.Visible;
                MeridiemPicker.SetItems(MeridiemItems, isLooping: true);
                HourPicker.SetNumericRange(1, 12, "00", isLooping: true);
            }

            MinutePicker.SetNumericRange(0, 59, "00", isLooping: true);
        }
        finally
        {
            _suppressEvent = false;
        }
    }

    private void OnPartChanged(object? sender, string value)
    {
        if (!_suppressEvent)
        {
            TimeChanged?.Invoke(this, GetCurrentTime());
        }
    }
}
