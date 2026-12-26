using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using OpenClock.Core.Formatting;
using OpenClock.Core.Models;
using OpenClock.Services;
using Windows.System;
using Windows.UI.Core;

namespace OpenClock.Pages;

public sealed class StopwatchLapRow
{
    public string IndexText { get; init; } = string.Empty;
    public string SplitText { get; init; } = string.Empty;
    public string TotalText { get; init; } = string.Empty;
    public string DeltaText { get; init; } = string.Empty;
    public Visibility FastestVisibility { get; init; } = Visibility.Collapsed;
    public Visibility SlowestVisibility { get; init; } = Visibility.Collapsed;
    public Visibility NormalVisibility { get; init; } = Visibility.Visible;
    public Visibility HasDeltaVisibility { get; init; } = Visibility.Collapsed;
}

public sealed partial class StopwatchPage : Page
{
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _renderTimer;
    private bool _isSubscribed;
    private bool _isExpandedDigits;
    private bool _wasLapTableVisible;
    private int _lastRenderedLapCount = -1;
    private int? _lastFastestIndex;
    private int? _lastSlowestIndex;

    public StopwatchPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Subscribe();
        ApplyCompactOverlayLayout(AppServices.Current.Window.IsCompactOverlay);
        RefreshAll(forceLapRebuild: true);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        Unsubscribe();
        StopRenderTimer();
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        Subscribe();
        ApplyCompactOverlayLayout(AppServices.Current.Window.IsCompactOverlay);
        RefreshAll(forceLapRebuild: true);
        RootGrid.Focus(Microsoft.UI.Xaml.FocusState.Pointer);
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        Unsubscribe();
        StopRenderTimer();
    }

    private void Subscribe()
    {
        if (_isSubscribed)
        {
            return;
        }

        _isSubscribed = true;
        AppServices.Current.Stopwatch.StateChanged += OnStopwatchStateChanged;
        AppServices.Current.Window.CompactOverlayChanged += OnCompactOverlayChanged;
    }

    private void Unsubscribe()
    {
        if (!_isSubscribed)
        {
            return;
        }

        _isSubscribed = false;
        AppServices.Current.Stopwatch.StateChanged -= OnStopwatchStateChanged;
        AppServices.Current.Window.CompactOverlayChanged -= OnCompactOverlayChanged;
    }

    private void EnsureRenderTimer()
    {
        if (_renderTimer is not null)
        {
            return;
        }

        var dispatcher = DispatcherQueue ?? Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        if (dispatcher is null)
        {
            return;
        }

        // Silky ~60fps centisecond roll while running; stopped completely when idle/paused/unloaded.
        _renderTimer = dispatcher.CreateTimer();
        _renderTimer.Interval = TimeSpan.FromMilliseconds(16);
        _renderTimer.IsRepeating = true;
        _renderTimer.Tick += OnRenderTimerTick;
    }

    private void StartRenderTimer()
    {
        EnsureRenderTimer();
        if (_renderTimer is not null && !_renderTimer.IsRunning)
        {
            _renderTimer.Start();
        }
    }

    private void StopRenderTimer()
    {
        if (_renderTimer is not null && _renderTimer.IsRunning)
        {
            _renderTimer.Stop();
        }
    }

    private void OnRenderTimerTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        var stopwatch = AppServices.Current.Stopwatch;
        UpdateDigits(stopwatch.Elapsed);
        if (stopwatch.State != StopwatchState.Running)
        {
            StopRenderTimer();
        }
    }

    private void OnStopwatchStateChanged(object? sender, EventArgs e)
    {
        var dispatcher = DispatcherQueue;
        if (dispatcher is not null)
        {
            dispatcher.TryEnqueue(() => RefreshAll(forceLapRebuild: false));
        }
    }

    private void OnCompactOverlayChanged(object? sender, bool isCompact)
    {
        var dispatcher = DispatcherQueue;
        if (dispatcher is not null)
        {
            dispatcher.TryEnqueue(() => ApplyCompactOverlayLayout(isCompact));
        }
    }

    private void ApplyCompactOverlayLayout(bool isCompact)
    {
        FullView.Visibility = isCompact ? Visibility.Collapsed : Visibility.Visible;
        CompactView.Visibility = isCompact ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshAll(bool forceLapRebuild)
    {
        var stopwatch = AppServices.Current.Stopwatch;
        var state = stopwatch.State;
        var elapsed = stopwatch.Elapsed;
        var laps = stopwatch.Laps;

        UpdateDigits(elapsed);

        var isRunning = state == StopwatchState.Running;
        var canReset = state != StopwatchState.Reset || elapsed > TimeSpan.Zero || laps.Count > 0;

        PlayPauseIcon.Glyph = isRunning ? "\uE769" : "\uE768";
        MiniPlayPauseIcon.Glyph = isRunning ? "\uE769" : "\uE768";
        var playTip = isRunning ? "일시 정지 (Space)" : (state == StopwatchState.Paused ? "계속 (Space)" : "시작 (Space)");
        ToolTipService.SetToolTip(PlayPauseButton, playTip);
        ToolTipService.SetToolTip(MiniPlayPauseButton, isRunning ? "일시 정지" : (state == StopwatchState.Paused ? "계속" : "시작"));

        LapButton.IsEnabled = isRunning;
        MiniLapButton.IsEnabled = isRunning;
        ResetButton.IsEnabled = canReset;
        MiniResetButton.IsEnabled = canReset;

        if (isRunning)
        {
            StartRenderTimer();
        }
        else
        {
            StopRenderTimer();
        }

        var fastestIndex = stopwatch.FastestLapIndex;
        var slowestIndex = stopwatch.SlowestLapIndex;
        if (forceLapRebuild ||
            laps.Count != _lastRenderedLapCount ||
            fastestIndex != _lastFastestIndex ||
            slowestIndex != _lastSlowestIndex)
        {
            RebuildLapList(laps, fastestIndex, slowestIndex);
        }

        UpdateHeroLayout(laps.Count > 0);
    }

    private void UpdateHeroLayout(bool hasLaps)
    {
        // Win11 Clock pins the idle Stopwatch hero near y=144..411 (leaving calm breathing room below for laps).
        if (hasLaps)
        {
            HeroContainer.Margin = new Thickness(0, 48, 0, 0);
            HeroContainer.Spacing = 22;
        }
        else
        {
            HeroContainer.Margin = new Thickness(0, 138, 0, 0);
            HeroContainer.Spacing = 34;
        }
    }

    private void UpdateDigits(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        var totalHours = (int)elapsed.TotalHours;
        var hoursStr = $"{totalHours:00}";
        var minutesStr = $"{elapsed.Minutes:00}";
        var secondsStr = $"{elapsed.Seconds:00}";
        var fractionPart = $".{elapsed.Milliseconds / 10:00}";

        if (HoursText.Text != hoursStr) HoursText.Text = hoursStr;
        if (MinutesText.Text != minutesStr) MinutesText.Text = minutesStr;
        if (SecondsText.Text != secondsStr) SecondsText.Text = secondsStr;
        if (CentisecondsText.Text != fractionPart) CentisecondsText.Text = fractionPart;
        MiniMainDigitsText.Text = $"{hoursStr}:{minutesStr}:{secondsStr}";
        MiniCentisecondsText.Text = fractionPart;
    }

    private void RebuildLapList(IReadOnlyList<StopwatchLap> laps, int? fastestIndex, int? slowestIndex)
    {
        _lastRenderedLapCount = laps.Count;
        _lastFastestIndex = fastestIndex;
        _lastSlowestIndex = slowestIndex;

        if (laps.Count == 0)
        {
            LapItemsControl.ItemsSource = null;
            LapTableCard.Visibility = Visibility.Collapsed;
            _wasLapTableVisible = false;
            return;
        }

        var showExtremes = laps.Count >= 2 && fastestIndex.HasValue && slowestIndex.HasValue && fastestIndex != slowestIndex;

        var rows = new List<StopwatchLapRow>(laps.Count);
        for (var i = laps.Count - 1; i >= 0; i--)
        {
            var lap = laps[i];
            var isFastest = showExtremes && lap.Index == fastestIndex;
            var isSlowest = showExtremes && lap.Index == slowestIndex;
            var hasDelta = lap.DeltaFromPrevious.HasValue;

            rows.Add(new StopwatchLapRow
            {
                IndexText = lap.Index.ToString(),
                SplitText = TimeFormatter.FormatStopwatch(lap.LapDuration),
                TotalText = TimeFormatter.FormatStopwatch(lap.TotalDuration),
                DeltaText = hasDelta ? $"이전 대비 {TimeFormatter.FormatDelta(lap.DeltaFromPrevious!.Value)}" : string.Empty,
                FastestVisibility = isFastest ? Visibility.Visible : Visibility.Collapsed,
                SlowestVisibility = isSlowest ? Visibility.Visible : Visibility.Collapsed,
                NormalVisibility = (!isFastest && !isSlowest) ? Visibility.Visible : Visibility.Collapsed,
                HasDeltaVisibility = hasDelta ? Visibility.Visible : Visibility.Collapsed,
            });
        }

        LapItemsControl.ItemsSource = rows;
        LapTableCard.Visibility = Visibility.Visible;

        if (!_wasLapTableVisible)
        {
            _wasLapTableVisible = true;
            AnimateLapTableEntrance();
        }
    }

    private void AnimatePulseScale(ScaleTransform transform)
    {
        if (!IsLoaded)
        {
            return;
        }

        var sb = new Storyboard();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var animX = new DoubleAnimation { From = 0.90, To = 1.0, Duration = TimeSpan.FromMilliseconds(160), EasingFunction = ease };
        Storyboard.SetTarget(animX, transform);
        Storyboard.SetTargetProperty(animX, "ScaleX");

        var animY = new DoubleAnimation { From = 0.90, To = 1.0, Duration = TimeSpan.FromMilliseconds(160), EasingFunction = ease };
        Storyboard.SetTarget(animY, transform);
        Storyboard.SetTargetProperty(animY, "ScaleY");

        sb.Children.Add(animX);
        sb.Children.Add(animY);
        sb.Begin();
    }

    private void AnimateLapTableEntrance()
    {
        if (!IsLoaded)
        {
            return;
        }

        var sb = new Storyboard();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var slide = new DoubleAnimation { From = 16.0, To = 0.0, Duration = TimeSpan.FromMilliseconds(220), EasingFunction = ease };
        Storyboard.SetTarget(slide, LapTableSlide);
        Storyboard.SetTargetProperty(slide, "Y");

        var fade = new DoubleAnimation { From = 0.0, To = 1.0, Duration = TimeSpan.FromMilliseconds(200), EasingFunction = ease };
        Storyboard.SetTarget(fade, LapTableCard);
        Storyboard.SetTargetProperty(fade, "Opacity");

        sb.Children.Add(slide);
        sb.Children.Add(fade);
        sb.Begin();
    }

    private void AnimateResetFeedback()
    {
        if (!IsLoaded)
        {
            return;
        }

        var sb = new Storyboard();
        var fade = new DoubleAnimation { From = 0.55, To = 1.0, Duration = TimeSpan.FromMilliseconds(180), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        Storyboard.SetTarget(fade, DigitsGrid);
        Storyboard.SetTargetProperty(fade, "Opacity");
        sb.Children.Add(fade);
        sb.Begin();
    }

    private void OnPlayPauseClick(object sender, RoutedEventArgs e)
    {
        AppServices.Current.Stopwatch.Toggle();
        AnimatePulseScale(PlayButtonScale);
        RefreshAll(forceLapRebuild: false);
    }

    private void OnLapClick(object sender, RoutedEventArgs e)
    {
        var stopwatch = AppServices.Current.Stopwatch;
        if (stopwatch.State == StopwatchState.Running)
        {
            stopwatch.RecordLap();
            AnimatePulseScale(LapButtonScale);
            RefreshAll(forceLapRebuild: true);
        }
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        AppServices.Current.Stopwatch.Reset();
        AnimatePulseScale(ResetButtonScale);
        AnimateResetFeedback();
        RefreshAll(forceLapRebuild: true);
    }

    private void OnToggleExpandedDigitsClick(object sender, RoutedEventArgs e)
    {
        _isExpandedDigits = !_isExpandedDigits;
        var mainSize = _isExpandedDigits ? 132.0 : 108.0;
        var mainLine = _isExpandedDigits ? 128.0 : 104.0;
        var fracSize = _isExpandedDigits ? 90.0 : 76.0;
        var fracLine = _isExpandedDigits ? 92.0 : 78.0;

        HoursText.FontSize = mainSize;
        HoursText.LineHeight = mainLine;
        Colon1Text.FontSize = mainSize;
        Colon1Text.LineHeight = mainLine;
        MinutesText.FontSize = mainSize;
        MinutesText.LineHeight = mainLine;
        Colon2Text.FontSize = mainSize;
        Colon2Text.LineHeight = mainLine;
        SecondsText.FontSize = mainSize;
        SecondsText.LineHeight = mainLine;
        CentisecondsText.FontSize = fracSize;
        CentisecondsText.LineHeight = fracLine;

        ExpandFocusIcon.Glyph = _isExpandedDigits ? "\uE73F" : "\uE740";
        ToolTipService.SetToolTip(ExpandFocusButton, _isExpandedDigits ? "기본 크기로 복원" : "화면 확대 전환");
    }

    private void OnEnterCompactOverlayClick(object sender, RoutedEventArgs e)
    {
        AppServices.Current.Window.EnterCompactOverlay(240, 160);
    }

    private void OnRootPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is TextBox or PasswordBox or AutoSuggestBox or RichEditBox)
        {
            return;
        }

        if (e.KeyStatus.WasKeyDown)
        {
            return;
        }

        var ctrlDown = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        var altDown = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(CoreVirtualKeyStates.Down);
        if (ctrlDown || altDown)
        {
            return;
        }

        var stopwatch = AppServices.Current.Stopwatch;
        switch (e.Key)
        {
            case VirtualKey.Space:
                stopwatch.Toggle();
                AnimatePulseScale(PlayButtonScale);
                RefreshAll(forceLapRebuild: false);
                e.Handled = true;
                break;

            case VirtualKey.L:
                if (stopwatch.State == StopwatchState.Running)
                {
                    stopwatch.RecordLap();
                    AnimatePulseScale(LapButtonScale);
                    RefreshAll(forceLapRebuild: true);
                    e.Handled = true;
                }
                break;

            case VirtualKey.R:
                if (stopwatch.State != StopwatchState.Reset || stopwatch.Elapsed > TimeSpan.Zero || stopwatch.Laps.Count > 0)
                {
                    stopwatch.Reset();
                    AnimatePulseScale(ResetButtonScale);
                    AnimateResetFeedback();
                    RefreshAll(forceLapRebuild: true);
                    e.Handled = true;
                }
                break;
        }
    }
}
