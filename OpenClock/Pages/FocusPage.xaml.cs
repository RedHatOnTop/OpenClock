using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using OpenClock.Core.Formatting;
using OpenClock.Core.Models;
using OpenClock.Core.Services;
using OpenClock.Services;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Text;
using FocusState = OpenClock.Core.Models.FocusState;
using XamlPath = Microsoft.UI.Xaml.Shapes.Path;

namespace OpenClock.Pages;

public sealed partial class FocusPage : Page
{
    private const int MinSessionMinutes = 15;
    private const int MaxSessionMinutes = 240;
    private const int SessionStepMinutes = 5;
    private const int MinDailyGoalMinutes = 15;
    private const int MaxDailyGoalMinutes = 480;
    private const double ActiveRingSize = 206.0;
    private const double ActiveRingRadius = 95.0;
    private const double GoalRingSize = 206.0;
    private const double GoalRingRadius = 94.0;
    private const string OffSoundId = "off";

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _countdownTimer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _volumeDebounceTimer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _goalSweepTimer;
    private bool _isSubscribed;
    private bool _suppressUiEvents;
    private bool _isFocusSoundOff;
    private bool _showingCompletionState;
    private int _lastCreditedMinutes;
    private int _lastNonZeroVolume = 65;
    private string _activeViewKey = string.Empty;
    private string _lastCountdownSecondKey = string.Empty;
    private double _displayedGoalRatio;
    private double _startGoalRatio;
    private double _targetGoalRatio;
    private DateTimeOffset _goalSweepStartUtc;
    private bool _goalRatioInitialized;

    public FocusPage()
    {
        InitializeComponent();
        InitSoundOptions();
        SizeChanged += OnPageSizeChanged;
        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
        ActualThemeChanged += OnPageActualThemeChanged;
    }

    private void InitSoundOptions()
    {
        _suppressUiEvents = true;
        try
        {
            FocusSoundComboBox.Items.Clear();
            FocusSoundComboBox.Items.Add(new ComboBoxItem { Content = "끄기", Tag = OffSoundId });
            foreach (var sound in SoundCatalog.All)
            {
                FocusSoundComboBox.Items.Add(new ComboBoxItem { Content = sound.DisplayNameKo, Tag = sound.Id });
            }

            SelectSoundItem(AppServices.Current.Focus.State.SelectedSoundId);
            _isFocusSoundOff = false;
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private string? GetSelectedSoundId() =>
        (FocusSoundComboBox.SelectedItem as ComboBoxItem)?.Tag as string;

    private void SelectSoundItem(string soundId)
    {
        foreach (var obj in FocusSoundComboBox.Items)
        {
            if (obj is ComboBoxItem item &&
                string.Equals(item.Tag as string, soundId, StringComparison.OrdinalIgnoreCase))
            {
                FocusSoundComboBox.SelectedItem = item;
                return;
            }
        }

        if (FocusSoundComboBox.Items.Count > 0)
        {
            FocusSoundComboBox.SelectedIndex = 0;
        }
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        SubscribeEvents();
        UpdateResponsiveLayout(ActualWidth);
        RefreshAllUI();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        UnsubscribeEvents();
        StopTimers();
        base.OnNavigatedFrom(e);
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        SubscribeEvents();
        UpdateResponsiveLayout(ActualWidth);
        RefreshAllUI();
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        UnsubscribeEvents();
        StopTimers();
    }

    private void SubscribeEvents()
    {
        if (_isSubscribed)
        {
            return;
        }

        var services = AppServices.Current;
        services.Focus.StateChanged += OnFocusStateChanged;
        services.Focus.PhaseCompleted += OnFocusPhaseCompleted;
        services.Coordinator.SettingsChanged += OnSettingsChanged;
        services.Audio.PlaybackStateChanged += OnAudioPlaybackStateChanged;
        services.Theme.ThemeChanged += OnThemeChanged;
        _isSubscribed = true;
    }

    private void UnsubscribeEvents()
    {
        if (!_isSubscribed)
        {
            return;
        }

        var services = AppServices.Current;
        services.Focus.StateChanged -= OnFocusStateChanged;
        services.Focus.PhaseCompleted -= OnFocusPhaseCompleted;
        services.Coordinator.SettingsChanged -= OnSettingsChanged;
        services.Audio.PlaybackStateChanged -= OnAudioPlaybackStateChanged;
        services.Theme.ThemeChanged -= OnThemeChanged;
        _isSubscribed = false;
    }

    private void StopTimers()
    {
        _countdownTimer?.Stop();
        _volumeDebounceTimer?.Stop();
        _goalSweepTimer?.Stop();
    }

    private void EnsureCountdownTimerState(bool shouldRun)
    {
        if (!shouldRun)
        {
            _countdownTimer?.Stop();
            return;
        }

        if (_countdownTimer is null && DispatcherQueue is { } dq)
        {
            _countdownTimer = dq.CreateTimer();
            _countdownTimer.Interval = TimeSpan.FromMilliseconds(33);
            _countdownTimer.IsRepeating = true;
            _countdownTimer.Tick += (_, _) => UpdateActiveCountdown();
        }

        if (_countdownTimer is not null && !_countdownTimer.IsRunning)
        {
            _countdownTimer.Start();
        }
    }

    private void AnimatePanelReveal(UIElement panel, TranslateTransform transform)
    {
        panel.Opacity = 0.0;
        transform.Y = 10.0;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var fade = new DoubleAnimation
        {
            From = 0.0,
            To = 1.0,
            Duration = TimeSpan.FromMilliseconds(160),
            EasingFunction = ease,
        };
        var slide = new DoubleAnimation
        {
            From = 10.0,
            To = 0.0,
            Duration = TimeSpan.FromMilliseconds(180),
            EasingFunction = ease,
        };
        Storyboard.SetTarget(fade, panel);
        Storyboard.SetTargetProperty(fade, "Opacity");
        Storyboard.SetTarget(slide, transform);
        Storyboard.SetTargetProperty(slide, "Y");

        var sb = new Storyboard();
        sb.Children.Add(fade);
        sb.Children.Add(slide);
        sb.Begin();
    }

    private void SwitchSessionView(string viewKey)
    {
        var changed = !string.IsNullOrEmpty(_activeViewKey) && !string.Equals(_activeViewKey, viewKey, StringComparison.Ordinal);
        _activeViewKey = viewKey;

        SetupPanel.Visibility = viewKey == "setup" ? Visibility.Visible : Visibility.Collapsed;
        ActivePanel.Visibility = viewKey == "active" ? Visibility.Visible : Visibility.Collapsed;
        CompletedPanel.Visibility = viewKey == "completed" ? Visibility.Visible : Visibility.Collapsed;

        if (changed)
        {
            if (viewKey == "setup")
            {
                AnimatePanelReveal(SetupPanel, SetupPanelTranslate);
            }
            else if (viewKey == "active")
            {
                AnimatePanelReveal(ActivePanel, ActivePanelTranslate);
            }
            else if (viewKey == "completed")
            {
                AnimatePanelReveal(CompletedPanel, CompletedPanelTranslate);
            }
        }
    }

    private void RunOnUi(Action action)
    {
        if (DispatcherQueue is { } dq)
        {
            if (dq.HasThreadAccess)
            {
                action();
            }
            else
            {
                dq.TryEnqueue(() => action());
            }
        }
    }

    private void OnFocusStateChanged(object? sender, EventArgs e) => RunOnUi(RefreshAllUI);
    private void OnSettingsChanged(object? sender, EventArgs e) => RunOnUi(UpdateActiveCountdown);
    private void OnAudioPlaybackStateChanged(object? sender, EventArgs e) => RunOnUi(UpdateSoundPlaybackUI);
    private void OnThemeChanged(object? sender, AppThemePreference e) => RunOnUi(RefreshAllUI);
    private void OnPageActualThemeChanged(FrameworkElement sender, object args) => RefreshAllUI();

    private void OnFocusPhaseCompleted(object? sender, FocusPhaseCompletedEventArgs args)
    {
        RunOnUi(() =>
        {
            if (args.SessionCompleted)
            {
                _showingCompletionState = true;
                _lastCreditedMinutes = args.CreditedFocusMinutes;
            }

            RefreshAllUI();
        });
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e) => UpdateResponsiveLayout(e.NewSize.Width);

    private void UpdateResponsiveLayout(double width)
    {
        if (width <= 0)
        {
            return;
        }

        if (width < 820)
        {
            LeftColumnDef.Width = new GridLength(1, GridUnitType.Star);
            RightColumnDef.Width = new GridLength(0);
            Grid.SetRow(LeftColumnPanel, 0);
            Grid.SetColumn(LeftColumnPanel, 0);
            Grid.SetRow(RightColumnPanel, 1);
            Grid.SetColumn(RightColumnPanel, 0);
            ColumnsGrid.ColumnSpacing = 0;
            ColumnsGrid.RowSpacing = 16;
            PageRootGrid.Padding = new Thickness(18, 16, 18, 28);
        }
        else
        {
            LeftColumnDef.Width = new GridLength(1.0, GridUnitType.Star);
            RightColumnDef.Width = new GridLength(1.0, GridUnitType.Star);
            Grid.SetRow(LeftColumnPanel, 0);
            Grid.SetColumn(LeftColumnPanel, 0);
            Grid.SetRow(RightColumnPanel, 0);
            Grid.SetColumn(RightColumnPanel, 1);
            ColumnsGrid.ColumnSpacing = 16;
            ColumnsGrid.RowSpacing = 16;
            PageRootGrid.Padding = new Thickness(28, 31, 46, 28);
        }
    }

    private void RefreshAllUI()
    {
        var services = AppServices.Current;
        var state = services.Focus.State;
        var tasks = services.Focus.Tasks;

        UpdateSessionCardUI(state, tasks);
        UpdateDailyProgressUI(state);
        UpdateTasksUI(state, tasks);
        UpdateSoundSelectionUI(state);
        UpdateSoundPlaybackUI();
    }

    private void UpdateSessionCardUI(FocusState state, IReadOnlyList<TaskItem> tasks)
    {
        var activeTask = state.ActiveTaskId.HasValue
            ? tasks.FirstOrDefault(t => t.Id == state.ActiveTaskId.Value && !t.IsCompleted)
            : null;

        if (state.ActivePhase != FocusPhase.Idle)
        {
            _showingCompletionState = false;
            SwitchSessionView("active");

            ActiveTaskPill.Visibility = activeTask is not null ? Visibility.Visible : Visibility.Collapsed;
            if (activeTask is not null)
            {
                ActiveTaskPillText.Text = activeTask.Title;
            }

            var isBreak = state.ActivePhase is FocusPhase.ShortBreak or FocusPhase.LongBreak;
            var phaseBrush = ResolveThemeBrush(isBreak ? "ClockSuccessBrush" : "ClockAccentBrush");
            PhaseBadgeText.Text = state.ActivePhase switch
            {
                FocusPhase.ShortBreak => "휴식 시간",
                FocusPhase.LongBreak => "긴 휴식",
                _ => "집중 시간",
            };
            PhaseBadgeDot.Fill = phaseBrush;
            PhaseBadgeBorder.BorderBrush = phaseBrush;
            PhaseBadgeBorder.Background = ResolveThemeBrush("ClockSubtleSurfaceBrush");
            ActiveArcPath.Stroke = phaseBrush;
            ActiveFullRingEllipse.Stroke = phaseBrush;

            var totalBlocks = Math.Max(1, state.ActivePlanBlocks.Count);
            var currentBlock = Math.Clamp(state.CurrentBlockIndex + 1, 1, totalBlocks);
            BlockProgressText.Text = $"{currentBlock} / {totalBlocks} 블록";

            PauseResumeIcon.Glyph = state.IsRunning ? "\uE769" : "\uE768";
            var pauseResumeLabel = state.IsRunning ? "일시 정지" : "계속";
            ToolTipService.SetToolTip(PauseResumeButton, pauseResumeLabel);
            AutomationProperties.SetName(PauseResumeButton, pauseResumeLabel);
            ActiveStateCaptionText.Text = state.IsRunning ? "남은 시간" : "일시 정지됨";

            UpdateActiveCountdown();
            EnsureCountdownTimerState(state.IsRunning);
            return;
        }

        EnsureCountdownTimerState(false);

        if (_showingCompletionState)
        {
            SwitchSessionView("completed");

            if (_lastCreditedMinutes > 0)
            {
                CompletedTitleText.Text = "집중 세션을 완료했습니다!";
                CompletedSummaryText.Text = $"오늘 집중 기록에 +{_lastCreditedMinutes}분이 추가되었습니다.";
            }
            else
            {
                CompletedTitleText.Text = "세션이 종료되었습니다";
                CompletedSummaryText.Text = "원할 때 새 집중 세션을 다시 시작할 수 있습니다.";
            }

            return;
        }

        SwitchSessionView("setup");

        var sessionMinutes = Math.Clamp(state.DefaultSessionMinutes, MinSessionMinutes, MaxSessionMinutes);
        DurationMinutesText.Text = sessionMinutes.ToString();
        DecrementDurationButton.IsEnabled = sessionMinutes > MinSessionMinutes;
        IncrementDurationButton.IsEnabled = sessionMinutes < MaxSessionMinutes;

        var planWithoutSkip = AppServices.Current.Focus.PlanSession(sessionMinutes, skipBreaks: false);
        var hasPossibleBreaks = planWithoutSkip.BreakCount > 0;

        _suppressUiEvents = true;
        try
        {
            SkipBreaksCheckBox.IsEnabled = hasPossibleBreaks;
            SkipBreaksCheckBox.IsChecked = hasPossibleBreaks && state.SkipBreaks;
        }
        finally
        {
            _suppressUiEvents = false;
        }

        if (!hasPossibleBreaks)
        {
            BreakSummaryText.Text = "휴식이 없습니다.";
        }
        else if (state.SkipBreaks)
        {
            BreakSummaryText.Text = $"휴식 없이 연속 집중 ({sessionMinutes}분)";
        }
        else
        {
            var effectivePlan = AppServices.Current.Focus.PlanSession(sessionMinutes, skipBreaks: false);
            BreakSummaryText.Text = $"휴식 {effectivePlan.BreakCount}회 (각 {state.ShortBreakMinutes}분)";
        }

        SetupTaskPill.Visibility = activeTask is not null ? Visibility.Visible : Visibility.Collapsed;
        if (activeTask is not null)
        {
            SetupTaskPillText.Text = activeTask.Title;
        }
    }

    private void UpdateActiveCountdown()
    {
        var services = AppServices.Current;
        var state = services.Focus.State;
        if (state.ActivePhase == FocusPhase.Idle)
        {
            EnsureCountdownTimerState(false);
            return;
        }

        var remaining = services.Focus.GetDisplayRemaining();
        var secondKey = TimeFormatter.FormatDurationCompact(remaining);
        if (!string.Equals(_lastCountdownSecondKey, secondKey, StringComparison.Ordinal))
        {
            _lastCountdownSecondKey = secondKey;
            ActiveCountdownText.Text = secondKey;
        }

        var duration = state.PhaseDuration;
        var progress = duration > TimeSpan.Zero
            ? Math.Clamp(remaining.TotalSeconds / duration.TotalSeconds, 0.0, 1.0)
            : 0.0;

        RenderCircularArc(ActiveArcPath, ActiveFullRingEllipse, ActiveRingSize, ActiveRingRadius, progress);

        if (state.IsRunning)
        {
            var use24 = services.Coordinator.Settings.Use24HourFormat;
            var endLocal = services.Coordinator.Clock.LocalNow + remaining;
            ExpectedEndText.Text = $"종료 예정: {TimeFormatter.FormatClockTimeKo(endLocal.Hour, endLocal.Minute, use24)}";
        }
        else
        {
            ExpectedEndText.Text = "일시 정지 중 — 재생을 눌러 계속하세요";
        }
    }

    private void UpdateDailyProgressUI(FocusState state)
    {
        var localNow = AppServices.Current.Coordinator.Clock.LocalNow;
        var yesterdayKey = localNow.Date.AddDays(-1).ToString("yyyy-MM-dd");
        var yesterdayMinutes = state.History
            .Where(h => string.Equals(h.LocalDateKey, yesterdayKey, StringComparison.Ordinal))
            .Sum(h => h.CompletedMinutes);

        YesterdayMinutesNumberText.Text = yesterdayMinutes.ToString();
        StreakDaysNumberText.Text = state.StreakDays.ToString();

        var (goalNum, goalUnit) = FormatGoalParts(state.DailyGoalMinutes);
        DailyGoalNumberText.Text = goalNum;
        DailyGoalUnitText.Text = goalUnit;

        var goalMinutes = Math.Max(1, state.DailyGoalMinutes);
        var ratio = Math.Clamp(state.CompletedMinutesToday / (double)goalMinutes, 0.0, 1.0);
        var goalReached = state.CompletedMinutesToday >= goalMinutes;

        var ringBrush = ResolveThemeBrush(goalReached ? "ClockSuccessBrush" : "ClockAccentBrush");
        GoalArcPath.Stroke = ringBrush;
        GoalFullRingEllipse.Stroke = ringBrush;
        AnimateGoalArcTo(ratio);

        GoalReachedBadgeText.Visibility = goalReached ? Visibility.Visible : Visibility.Collapsed;
        TodayCompletedText.Text = $"완료됨: {state.CompletedMinutesToday}분";
    }

    private void AnimateGoalArcTo(double targetRatio)
    {
        targetRatio = Math.Clamp(targetRatio, 0.0, 1.0);
        if (!_goalRatioInitialized || Math.Abs(targetRatio - _displayedGoalRatio) < 0.002 || DispatcherQueue is null)
        {
            _goalRatioInitialized = true;
            _goalSweepTimer?.Stop();
            _displayedGoalRatio = targetRatio;
            _targetGoalRatio = targetRatio;
            RenderCircularArc(GoalArcPath, GoalFullRingEllipse, GoalRingSize, GoalRingRadius, targetRatio);
            return;
        }

        _startGoalRatio = _displayedGoalRatio;
        _targetGoalRatio = targetRatio;
        _goalSweepStartUtc = DateTimeOffset.UtcNow;

        if (_goalSweepTimer is null)
        {
            _goalSweepTimer = DispatcherQueue.CreateTimer();
            _goalSweepTimer.Interval = TimeSpan.FromMilliseconds(16);
            _goalSweepTimer.IsRepeating = true;
            _goalSweepTimer.Tick += (_, _) =>
            {
                const double durationMs = 420.0;
                var t = Math.Clamp((DateTimeOffset.UtcNow - _goalSweepStartUtc).TotalMilliseconds / durationMs, 0.0, 1.0);
                var eased = 1.0 - Math.Pow(1.0 - t, 3.0);
                _displayedGoalRatio = _startGoalRatio + ((_targetGoalRatio - _startGoalRatio) * eased);
                RenderCircularArc(GoalArcPath, GoalFullRingEllipse, GoalRingSize, GoalRingRadius, _displayedGoalRatio);
                if (t >= 1.0)
                {
                    _goalSweepTimer?.Stop();
                }
            };
        }

        if (!_goalSweepTimer.IsRunning)
        {
            _goalSweepTimer.Start();
        }
    }

    private static (string Number, string Unit) FormatGoalParts(int minutes)
    {
        if (minutes % 60 == 0 && minutes >= 60)
        {
            return ((minutes / 60).ToString(), "시간");
        }

        if (minutes >= 60)
        {
            return ($"{minutes / 60}:{minutes % 60:00}", "시간");
        }

        return (minutes.ToString(), "분");
    }

    private static string FormatGoalLabel(int minutes)
    {
        var hours = minutes / 60;
        var mins = minutes % 60;
        if (hours > 0 && mins == 0)
        {
            return $"{hours}시간";
        }

        if (hours > 0)
        {
            return $"{hours}시간 {mins}분";
        }

        return $"{minutes}분";
    }

    private void UpdateTasksUI(FocusState state, IReadOnlyList<TaskItem> tasks)
    {
        var completedCount = tasks.Count(t => t.IsCompleted);
        TasksCountText.Text = tasks.Count == 0 ? "0개" : $"{completedCount}/{tasks.Count} 완료";

        TasksListPanel.Children.Clear();
        if (tasks.Count == 0)
        {
            TasksEmptyPanel.Visibility = Visibility.Visible;
            TasksListPanel.Visibility = Visibility.Collapsed;
            return;
        }

        TasksEmptyPanel.Visibility = Visibility.Collapsed;
        TasksListPanel.Visibility = Visibility.Visible;

        foreach (var task in tasks)
        {
            TasksListPanel.Children.Add(BuildTaskRow(task, state.ActiveTaskId == task.Id && !task.IsCompleted));
        }
    }

    private UIElement BuildTaskRow(TaskItem task, bool isSelected)
    {
        var rowBg = isSelected
            ? ResolveThemeBrush("FocusSelectedTaskBrush")
            : ResolveThemeBrush("ClockSubtleSurfaceBrush");
        var borderBrush = ResolveThemeBrush("ClockCardBorderBrush");
        var primaryBrush = ResolveThemeBrush("ClockTextPrimaryBrush");
        var secondaryBrush = ResolveThemeBrush("ClockTextSecondaryBrush");
        var tertiaryBrush = ResolveThemeBrush("ClockTextTertiaryBrush");
        var accentBrush = ResolveThemeBrush("ClockAccentBrush");
        var accentTextBrush = ResolveThemeBrush("ClockAccentTextBrush");
        var dangerBrush = ResolveThemeBrush("ClockDangerBrush");

        var rowBorder = new Border
        {
            Background = rowBg,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 8, 6, 8),
            BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(150) },
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) },
        };

        var grid = new Grid
        {
            ColumnSpacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var checkButton = new Button
        {
            Width = 22,
            Height = 22,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(11),
            Background = task.IsCompleted ? accentBrush : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderBrush = task.IsCompleted ? accentBrush : secondaryBrush,
            BorderThickness = new Thickness(1.5),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var checkLabel = task.IsCompleted ? "미완료로 표시" : "완료로 표시";
        ToolTipService.SetToolTip(checkButton, checkLabel);
        AutomationProperties.SetName(checkButton, checkLabel);
        if (task.IsCompleted)
        {
            checkButton.Content = new FontIcon
            {
                FontFamily = (FontFamily)Application.Current.Resources["ClockIconFontFamily"],
                FontSize = 10,
                Foreground = accentTextBrush,
                Glyph = "\uE73E",
            };
        }

        var taskId = task.Id;
        checkButton.Click += (_, _) => AppServices.Current.Focus.ToggleTaskComplete(taskId);
        Grid.SetColumn(checkButton, 0);
        grid.Children.Add(checkButton);

        var titleContainer = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        if (!task.IsCompleted)
        {
            titleContainer.Tapped += (_, _) => ToggleSelectTaskForFocus(taskId, isSelected);
        }

        titleContainer.Children.Add(new TextBlock
        {
            Text = task.Title,
            FontFamily = (FontFamily)Application.Current.Resources["ClockTextFontFamily"],
            FontSize = 13.5,
            Foreground = task.IsCompleted ? tertiaryBrush : primaryBrush,
            TextWrapping = TextWrapping.Wrap,
            TextDecorations = task.IsCompleted ? TextDecorations.Strikethrough : TextDecorations.None,
        });

        if (isSelected)
        {
            titleContainer.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderBrush = accentBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(0, 2, 0, 0),
                Child = new TextBlock
                {
                    Text = "집중 대상",
                    FontFamily = (FontFamily)Application.Current.Resources["ClockTextFontFamily"],
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = accentBrush,
                },
            });
        }

        Grid.SetColumn(titleContainer, 1);
        grid.Children.Add(titleContainer);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (!task.IsCompleted)
        {
            var starBtn = CreateTaskIconButton(
                isSelected ? "\uE735" : "\uE734",
                isSelected ? "선택 해제" : "집중 작업으로 선택",
                isSelected ? accentBrush : secondaryBrush);
            starBtn.Click += (_, _) => ToggleSelectTaskForFocus(taskId, isSelected);
            actions.Children.Add(starBtn);
        }

        var editBtn = CreateTaskIconButton("\uE70F", "작업 이름 수정", secondaryBrush);
        editBtn.Click += async (_, _) => await ShowEditTaskDialogAsync(task);
        actions.Children.Add(editBtn);

        var deleteBtn = CreateTaskIconButton("\uE74D", "작업 삭제", dangerBrush);
        deleteBtn.Click += (_, _) => AppServices.Current.Focus.DeleteTask(taskId);
        actions.Children.Add(deleteBtn);

        Grid.SetColumn(actions, 2);
        grid.Children.Add(actions);

        rowBorder.Child = grid;
        return rowBorder;
    }

    private static Button CreateTaskIconButton(string glyph, string tooltip, Brush foreground)
    {
        var btn = new Button
        {
            Style = (Style)Application.Current.Resources["ClockIconButtonStyle"],
            Width = 28,
            Height = 28,
            Content = new FontIcon
            {
                FontFamily = (FontFamily)Application.Current.Resources["ClockIconFontFamily"],
                FontSize = 12,
                Foreground = foreground,
                Glyph = glyph,
            },
        };
        ToolTipService.SetToolTip(btn, tooltip);
        AutomationProperties.SetName(btn, tooltip);
        return btn;
    }

    private static void ToggleSelectTaskForFocus(Guid taskId, bool currentlySelected) =>
        AppServices.Current.Focus.SelectTaskForFocus(currentlySelected ? null : taskId);

    private void UpdateSoundSelectionUI(FocusState state)
    {
        if (_isFocusSoundOff)
        {
            return;
        }

        _suppressUiEvents = true;
        try
        {
            if (!string.Equals(GetSelectedSoundId(), state.SelectedSoundId, StringComparison.OrdinalIgnoreCase))
            {
                SelectSoundItem(state.SelectedSoundId);
            }
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void UpdateSoundPlaybackUI()
    {
        var audio = AppServices.Current.Audio;
        var selectedId = GetSelectedSoundId();
        var isOff = string.IsNullOrEmpty(selectedId) || selectedId == OffSoundId;
        var isPlayingSelected = !isOff && audio.IsPlaying && string.Equals(audio.CurrentSoundId, selectedId, StringComparison.OrdinalIgnoreCase);

        FocusSoundPlayButton.IsEnabled = !isOff;
        FocusSoundPlayIcon.Glyph = isPlayingSelected ? "\uE71A" : "\uE768";
        var playStopLabel = isPlayingSelected ? "중지" : "재생";
        ToolTipService.SetToolTip(FocusSoundPlayButton, playStopLabel);
        AutomationProperties.SetName(FocusSoundPlayButton, playStopLabel);

        FocusSoundPlayButton.Background = ResolveThemeBrush(isPlayingSelected ? "ClockAccentBrush" : "ClockSubtleSurfaceBrush");
        FocusSoundPlayIcon.Foreground = ResolveThemeBrush(isPlayingSelected ? "ClockAccentTextBrush" : "ClockTextPrimaryBrush");
        FocusVolumeIcon.Glyph = (int)Math.Round(FocusVolumeSlider.Value) == 0 ? "\uE74F" : "\uE767";
    }

    private static void RenderCircularArc(XamlPath arcPath, Ellipse fullRing, double size, double radius, double progress)
    {
        progress = Math.Clamp(progress, 0.0, 1.0);
        if (progress <= 0.0005)
        {
            arcPath.Data = null;
            fullRing.Visibility = Visibility.Collapsed;
            return;
        }

        if (progress >= 0.9995)
        {
            arcPath.Data = null;
            fullRing.Visibility = Visibility.Visible;
            return;
        }

        fullRing.Visibility = Visibility.Collapsed;
        var center = size / 2.0;
        var angle = progress * 2.0 * Math.PI;
        var figure = new PathFigure
        {
            StartPoint = new Point(center, center - radius),
            IsClosed = false,
            IsFilled = false,
        };
        figure.Segments.Add(new ArcSegment
        {
            Point = new Point(center + (radius * Math.Sin(angle)), center - (radius * Math.Cos(angle))),
            Size = new Size(radius, radius),
            IsLargeArc = progress > 0.5,
            SweepDirection = SweepDirection.Clockwise,
        });

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        arcPath.Data = geometry;
    }

    private Brush ResolveThemeBrush(string key)
    {
        var isLight = ActualTheme == ElementTheme.Light ||
                      (ActualTheme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Light);
        var themeKey = isLight ? "Light" : "Dark";

        if (Resources.MergedDictionaries.Count > 0 || Resources.ThemeDictionaries.Count > 0)
        {
            if (TryLookupThemeDict(Resources, themeKey, key, out var localBrush))
            {
                return localBrush;
            }

            foreach (var dict in Resources.MergedDictionaries)
            {
                if (TryLookupThemeDict(dict, themeKey, key, out var mergedLocal))
                {
                    return mergedLocal;
                }
            }
        }

        foreach (var dict in Application.Current.Resources.MergedDictionaries)
        {
            if (TryLookupThemeDict(dict, themeKey, key, out var appBrush))
            {
                return appBrush;
            }
        }

        return Application.Current.Resources.TryGetValue(key, out var fallbackObj) && fallbackObj is Brush fallback
            ? fallback
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    private static bool TryLookupThemeDict(ResourceDictionary dict, string themeKey, string key, out Brush brush)
    {
        if (dict.ThemeDictionaries.TryGetValue(themeKey, out var themedObj) &&
            themedObj is ResourceDictionary themeDict &&
            themeDict.TryGetValue(key, out var brushObj) &&
            brushObj is Brush found)
        {
            brush = found;
            return true;
        }

        brush = null!;
        return false;
    }

    private void OnDecrementDurationClick(object sender, RoutedEventArgs e)
    {
        var current = AppServices.Current.Focus.State.DefaultSessionMinutes;
        var next = Math.Clamp(((current - SessionStepMinutes) / SessionStepMinutes) * SessionStepMinutes, MinSessionMinutes, MaxSessionMinutes);
        if (next == current && current > MinSessionMinutes)
        {
            next = Math.Max(MinSessionMinutes, current - SessionStepMinutes);
        }

        AppServices.Current.Focus.SetDefaultSessionMinutes(next);
    }

    private void OnIncrementDurationClick(object sender, RoutedEventArgs e)
    {
        var current = AppServices.Current.Focus.State.DefaultSessionMinutes;
        AppServices.Current.Focus.SetDefaultSessionMinutes(Math.Clamp(current + SessionStepMinutes, MinSessionMinutes, MaxSessionMinutes));
    }

    private void OnSkipBreaksChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressUiEvents)
        {
            AppServices.Current.Focus.SetSkipBreaks(SkipBreaksCheckBox.IsChecked == true);
        }
    }

    private void OnStartSessionClick(object sender, RoutedEventArgs e)
    {
        _showingCompletionState = false;
        var state = AppServices.Current.Focus.State;
        AppServices.Current.Focus.StartSession(
            Math.Clamp(state.DefaultSessionMinutes, MinSessionMinutes, MaxSessionMinutes),
            SkipBreaksCheckBox.IsChecked == true);
        // Keep keyboard focus rect off FocusSoundComboBox when StartSessionButton collapses.
        PauseResumeButton.Focus(Microsoft.UI.Xaml.FocusState.Pointer);
    }

    private void OnPauseResumeClick(object sender, RoutedEventArgs e)
    {
        var state = AppServices.Current.Focus.State;
        if (state.IsRunning)
        {
            AppServices.Current.Focus.Pause();
        }
        else if (state.IsPaused)
        {
            AppServices.Current.Focus.Resume();
        }
    }

    private void OnSkipPhaseClick(object sender, RoutedEventArgs e) => AppServices.Current.Focus.SkipPhase();

    private void OnStopSessionClick(object sender, RoutedEventArgs e)
    {
        _showingCompletionState = false;
        AppServices.Current.Focus.ResetSession();
    }

    private void OnBackToSetupClick(object sender, RoutedEventArgs e)
    {
        _showingCompletionState = false;
        RefreshAllUI();
    }

    private void OnClearSelectedTaskClick(object sender, RoutedEventArgs e) =>
        AppServices.Current.Focus.SelectTaskForFocus(null);

    private void OnFocusSoundSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents)
        {
            return;
        }

        var selectedId = GetSelectedSoundId();
        if (string.IsNullOrEmpty(selectedId))
        {
            return;
        }

        var audio = AppServices.Current.Audio;
        if (selectedId == OffSoundId)
        {
            _isFocusSoundOff = true;
            if (audio.IsPlaying)
            {
                audio.Stop();
            }

            UpdateSoundPlaybackUI();
            return;
        }

        _isFocusSoundOff = false;
        AppServices.Current.Focus.SetSelectedSound(selectedId);
        if (audio.IsPlaying)
        {
            audio.Play(selectedId, loop: true, volume: FocusVolumeSlider.Value / 100.0);
        }

        UpdateSoundPlaybackUI();
    }

    private void OnFocusSoundPlayClick(object sender, RoutedEventArgs e)
    {
        var selectedId = GetSelectedSoundId();
        if (string.IsNullOrEmpty(selectedId) || selectedId == OffSoundId)
        {
            return;
        }

        var audio = AppServices.Current.Audio;
        if (audio.IsPlaying && string.Equals(audio.CurrentSoundId, selectedId, StringComparison.OrdinalIgnoreCase))
        {
            audio.Stop();
        }
        else
        {
            audio.Play(selectedId, loop: true, volume: FocusVolumeSlider.Value / 100.0);
        }

        UpdateSoundPlaybackUI();
    }

    private void OnFocusVolumeMuteClick(object sender, RoutedEventArgs e)
    {
        var current = (int)Math.Round(FocusVolumeSlider.Value);
        if (current > 0)
        {
            _lastNonZeroVolume = current;
            FocusVolumeSlider.Value = 0;
        }
        else
        {
            FocusVolumeSlider.Value = _lastNonZeroVolume > 0 ? _lastNonZeroVolume : 65;
        }
    }

    private void OnFocusVolumeSliderValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (FocusVolumeText is null)
        {
            return;
        }

        var vol = (int)Math.Round(e.NewValue);
        FocusVolumeText.Text = $"{vol}%";
        FocusVolumeIcon.Glyph = vol == 0 ? "\uE74F" : "\uE767";
        if (vol > 0)
        {
            _lastNonZeroVolume = vol;
        }

        var audio = AppServices.Current.Audio;
        var selectedId = GetSelectedSoundId();
        if (!string.IsNullOrEmpty(selectedId) &&
            selectedId != OffSoundId &&
            audio.IsPlaying &&
            string.Equals(audio.CurrentSoundId, selectedId, StringComparison.OrdinalIgnoreCase))
        {
            if (_volumeDebounceTimer is null && DispatcherQueue is { } dq)
            {
                _volumeDebounceTimer = dq.CreateTimer();
                _volumeDebounceTimer.Interval = TimeSpan.FromMilliseconds(250);
                _volumeDebounceTimer.IsRepeating = false;
                _volumeDebounceTimer.Tick += (_, _) =>
                {
                    var curId = GetSelectedSoundId();
                    if (!string.IsNullOrEmpty(curId) && curId != OffSoundId && AppServices.Current.Audio.IsPlaying)
                    {
                        AppServices.Current.Audio.Play(curId, loop: true, volume: FocusVolumeSlider.Value / 100.0);
                    }
                };
            }

            _volumeDebounceTimer?.Stop();
            _volumeDebounceTimer?.Start();
        }
    }

    private void OnAddTaskClick(object sender, RoutedEventArgs e) => SubmitNewTask();

    private void OnNewTaskKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            SubmitNewTask();
            e.Handled = true;
        }
    }

    private void SubmitNewTask()
    {
        var title = NewTaskTextBox.Text?.Trim();
        if (!string.IsNullOrEmpty(title))
        {
            AppServices.Current.Focus.AddTask(title, selectForFocus: false);
            NewTaskTextBox.Text = string.Empty;
        }
    }

    private async void OnEditDailyGoalClick(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is null)
        {
            return;
        }

        var selectedGoal = Math.Clamp(AppServices.Current.Focus.State.DailyGoalMinutes, MinDailyGoalMinutes, MaxDailyGoalMinutes);
        var goalReadout = new TextBlock
        {
            Text = FormatGoalLabel(selectedGoal),
            Style = (Style)Application.Current.Resources["ClockTabularTextStyle"],
            FontSize = 28,
            FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var subReadout = new TextBlock
        {
            Text = $"{selectedGoal}분 (범위: 15분 ~ 480분)",
            Style = (Style)Application.Current.Resources["ClockCaptionTextStyle"],
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var slider = new Slider
        {
            Minimum = MinDailyGoalMinutes,
            Maximum = MaxDailyGoalMinutes,
            StepFrequency = 15,
            TickFrequency = 60,
            Value = selectedGoal,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 8, 0, 4),
        };
        slider.ValueChanged += (_, args) =>
        {
            selectedGoal = (int)Math.Round(args.NewValue);
            goalReadout.Text = FormatGoalLabel(selectedGoal);
            subReadout.Text = $"{selectedGoal}분 (범위: 15분 ~ 480분)";
        };

        var presets = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
        };
        foreach (var presetMin in new[] { 30, 60, 120, 180, 240 })
        {
            var btn = new Button
            {
                Style = (Style)Application.Current.Resources["ClockPillButtonStyle"],
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(12, 4, 12, 4),
                Content = FormatGoalLabel(presetMin),
            };
            btn.Click += (_, _) => slider.Value = presetMin;
            presets.Children.Add(btn);
        }

        var content = new StackPanel { Spacing = 6, MinWidth = 300 };
        content.Children.Add(goalReadout);
        content.Children.Add(subReadout);
        content.Children.Add(slider);
        content.Children.Add(presets);

        var dialog = new ContentDialog
        {
            Title = "일일 목표 설정",
            Content = content,
            PrimaryButtonText = "저장",
            CloseButtonText = "취소",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            AppServices.Current.Focus.SetDailyGoal(Math.Clamp((int)Math.Round(slider.Value), MinDailyGoalMinutes, MaxDailyGoalMinutes));
        }
    }

    private async Task ShowEditTaskDialogAsync(TaskItem task)
    {
        if (XamlRoot is null)
        {
            return;
        }

        var input = new TextBox
        {
            Text = task.Title,
            PlaceholderText = "작업 이름",
            CornerRadius = new CornerRadius(4),
            MinWidth = 280,
        };
        input.SelectAll();

        var dialog = new ContentDialog
        {
            Title = "작업 이름 수정",
            Content = input,
            PrimaryButtonText = "저장",
            CloseButtonText = "취소",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            var updatedTitle = input.Text?.Trim();
            if (!string.IsNullOrEmpty(updatedTitle))
            {
                AppServices.Current.Focus.UpdateTaskTitle(task.Id, updatedTitle);
            }
        }
    }
}
