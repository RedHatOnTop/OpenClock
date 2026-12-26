using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.System;

namespace OpenClock.Controls;

/// <summary>
/// Clean-room compact single-row looping picker with floating chevrons and synchronous updates
/// on click, press-and-hold, mouse wheel, keyboard arrows, and digit type-ahead.
/// Deliberately uses zero x:Bind and zero Loaded initialization guards so rapid first-open
/// flyout edits can never be dropped.
/// </summary>
public sealed partial class LoopingPicker : UserControl
{
    private readonly List<string> _items = new();
    private int _selectedIndex;
    private bool _isLooping = true;
    private bool _isNumericRange;
    private int _minValue;
    private int _maxValue;
    private string _numericFormat = "00";
    private string _typeBuffer = string.Empty;
    private DateTimeOffset _lastTypeUtc = DateTimeOffset.MinValue;
    private bool _isFocused;
    private Storyboard? _rollStoryboard;

    public event EventHandler<string>? ValueChanged;

    public LoopingPicker()
    {
        InitializeComponent();
        SetNumericRange(0, 59, "00");
        ApplyFocusVisual();
    }

    public bool IsLooping
    {
        get => _isLooping;
        set
        {
            _isLooping = value;
            RenderLive();
        }
    }

    public double PickerWidth
    {
        get => RootGrid.Width;
        set => RootGrid.Width = value;
    }

    public double ValueFontSize
    {
        get => CurrentText.FontSize;
        set => CurrentText.FontSize = value;
    }

    public int SelectedIndex
    {
        get => GetCurrentIndex();
        set => SetSelectedIndex(value, raiseEvent: false);
    }

    public string SelectedValue
    {
        get => GetCurrentValue();
        set => SetSelectedValue(value, raiseEvent: false);
    }

    public void SetNumericRange(int min, int max, string format = "00", bool isLooping = true)
    {
        if (max < min)
        {
            (min, max) = (max, min);
        }

        _isNumericRange = true;
        _minValue = min;
        _maxValue = max;
        _numericFormat = format;
        _isLooping = isLooping;
        _items.Clear();
        for (var v = min; v <= max; v++)
        {
            _items.Add(v.ToString(format));
        }

        _selectedIndex = Math.Clamp(_selectedIndex, 0, Math.Max(0, _items.Count - 1));
        RenderLive();
    }

    public void SetItems(IReadOnlyList<string> items, bool isLooping = true)
    {
        ArgumentNullException.ThrowIfNull(items);
        _isNumericRange = false;
        _isLooping = isLooping;
        _items.Clear();
        foreach (var item in items)
        {
            _items.Add(item);
        }

        _selectedIndex = Math.Clamp(_selectedIndex, 0, Math.Max(0, _items.Count - 1));
        RenderLive();
    }

    public void SetNumericValue(int value, bool raiseEvent = false)
    {
        if (!_isNumericRange || _items.Count == 0)
        {
            return;
        }

        var clamped = Math.Clamp(value, _minValue, _maxValue);
        SetSelectedIndex(clamped - _minValue, raiseEvent);
    }

    public void SetSelectedValue(string value, bool raiseEvent = false)
    {
        var idx = _items.FindIndex(i => string.Equals(i, value, StringComparison.Ordinal));
        if (idx >= 0)
        {
            SetSelectedIndex(idx, raiseEvent);
        }
    }

    public void SetSelectedIndex(int index, bool raiseEvent = false)
    {
        if (_items.Count == 0)
        {
            CurrentText.Text = string.Empty;
            return;
        }

        var normalized = NormalizeIndex(index);
        var previousText = CurrentText.Text;
        _selectedIndex = normalized;
        RenderLive();

        if (raiseEvent && !string.Equals(previousText, CurrentText.Text, StringComparison.Ordinal))
        {
            ValueChanged?.Invoke(this, CurrentText.Text);
        }
    }

    public void Step(int delta)
    {
        if (_items.Count == 0 || delta == 0)
        {
            return;
        }

        _typeBuffer = string.Empty;
        // Commit value and displayed text synchronously BEFORE any visual animation (zero Loaded race).
        SetSelectedIndex(GetCurrentIndex() + delta, raiseEvent: true);
        PlayRollAnimation(delta > 0 ? 1 : -1);
    }

    /// <summary>
    /// Always reads the live displayed text directly so callers never get stale cached state.
    /// </summary>
    public string GetCurrentValue() => CurrentText.Text ?? string.Empty;

    /// <summary>
    /// Resolves the live displayed text directly against the active item list.
    /// </summary>
    public int GetCurrentIndex()
    {
        var liveText = CurrentText.Text;
        if (!string.IsNullOrEmpty(liveText))
        {
            var idx = _items.FindIndex(i => string.Equals(i, liveText, StringComparison.Ordinal));
            if (idx >= 0)
            {
                return idx;
            }
        }

        return Math.Clamp(_selectedIndex, 0, Math.Max(0, _items.Count - 1));
    }

    /// <summary>
    /// Parses the live displayed numeric value directly from the center TextBlock.
    /// </summary>
    public int GetCurrentNumericValue()
    {
        var liveText = CurrentText.Text;
        if (int.TryParse(liveText, out var parsed))
        {
            return _isNumericRange ? Math.Clamp(parsed, _minValue, _maxValue) : parsed;
        }

        return _isNumericRange ? _minValue + GetCurrentIndex() : GetCurrentIndex();
    }

    private void RenderLive()
    {
        if (_items.Count == 0)
        {
            CurrentText.Text = string.Empty;
            return;
        }

        var currIdx = Math.Clamp(_selectedIndex, 0, _items.Count - 1);
        CurrentText.Text = _items[currIdx];
    }

    private int NormalizeIndex(int index)
    {
        var count = _items.Count;
        if (count == 0)
        {
            return 0;
        }

        if (_isLooping)
        {
            var mod = index % count;
            return mod < 0 ? mod + count : mod;
        }

        return Math.Clamp(index, 0, count - 1);
    }

    private void ApplyFocusVisual()
    {
        FocusHighlight.Opacity = _isFocused ? 1.0 : 0.0;
        CurrentText.Opacity = _isFocused ? 1.0 : 0.78;
    }

    private void PlayRollAnimation(int direction)
    {
        _rollStoryboard?.Stop();
        var targetOpacity = _isFocused ? 1.0 : 0.78;

        // Strictly visual-only animation; skip immediately if not yet loaded so zero state is deferred.
        if (!IsLoaded || string.IsNullOrEmpty(CurrentText.Text))
        {
            TextSlideTransform.Y = 0;
            CurrentText.Opacity = targetOpacity;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = new Duration(TimeSpan.FromMilliseconds(130));

        var slide = new DoubleAnimation
        {
            From = direction * 18.0,
            To = 0.0,
            Duration = duration,
            EasingFunction = ease,
        };
        Storyboard.SetTarget(slide, TextSlideTransform);
        Storyboard.SetTargetProperty(slide, "Y");

        var fade = new DoubleAnimation
        {
            From = 0.35,
            To = targetOpacity,
            Duration = duration,
            EasingFunction = ease,
        };
        Storyboard.SetTarget(fade, CurrentText);
        Storyboard.SetTargetProperty(fade, "Opacity");

        var sb = new Storyboard();
        sb.Children.Add(slide);
        sb.Children.Add(fade);
        _rollStoryboard = sb;
        sb.Begin();
    }

    private void OnGotFocus(object sender, RoutedEventArgs e)
    {
        _isFocused = true;
        ApplyFocusVisual();
    }

    private void OnLostFocus(object sender, RoutedEventArgs e)
    {
        _isFocused = false;
        ApplyFocusVisual();
    }

    private void OnValueBoxTapped(object sender, TappedRoutedEventArgs e) => Focus(FocusState.Pointer);

    private void OnUpClick(object sender, RoutedEventArgs e)
    {
        Focus(FocusState.Pointer);
        Step(-1);
    }

    private void OnDownClick(object sender, RoutedEventArgs e)
    {
        Focus(FocusState.Pointer);
        Step(1);
    }

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var delta = e.GetCurrentPoint(this).Properties.MouseWheelDelta;
        if (delta != 0)
        {
            Focus(FocusState.Pointer);
            Step(delta > 0 ? -1 : 1);
            e.Handled = true;
        }
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Up:
                Step(-1);
                e.Handled = true;
                return;
            case VirtualKey.Down:
                Step(1);
                e.Handled = true;
                return;
            case VirtualKey.PageUp:
                Step(-5);
                e.Handled = true;
                return;
            case VirtualKey.PageDown:
                Step(5);
                e.Handled = true;
                return;
            case VirtualKey.Home:
                SetSelectedIndex(0, raiseEvent: true);
                e.Handled = true;
                return;
            case VirtualKey.End:
                SetSelectedIndex(_items.Count - 1, raiseEvent: true);
                e.Handled = true;
                return;
        }

        if (_isNumericRange && TryExtractDigit(e.Key, out var digit))
        {
            var now = DateTimeOffset.UtcNow;
            if ((now - _lastTypeUtc).TotalMilliseconds > 900)
            {
                _typeBuffer = string.Empty;
            }

            _lastTypeUtc = now;
            var maxDigits = Math.Max(1, _maxValue.ToString().Length);
            _typeBuffer += digit.ToString();
            if (_typeBuffer.Length > maxDigits)
            {
                _typeBuffer = _typeBuffer[^maxDigits..];
            }

            if (int.TryParse(_typeBuffer, out var typed))
            {
                if (typed > _maxValue)
                {
                    _typeBuffer = digit.ToString();
                    typed = digit;
                }

                if (typed >= _minValue && typed <= _maxValue)
                {
                    SetNumericValue(typed, raiseEvent: true);
                }
            }

            e.Handled = true;
        }
    }

    private static bool TryExtractDigit(VirtualKey key, out int digit)
    {
        if (key >= VirtualKey.Number0 && key <= VirtualKey.Number9)
        {
            digit = key - VirtualKey.Number0;
            return true;
        }

        if (key >= VirtualKey.NumberPad0 && key <= VirtualKey.NumberPad9)
        {
            digit = key - VirtualKey.NumberPad0;
            return true;
        }

        digit = 0;
        return false;
    }
}
