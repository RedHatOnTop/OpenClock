using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using OpenClock.Controls;
using OpenClock.Core.Formatting;
using OpenClock.Core.Models;
using OpenClock.Services;
using Windows.Foundation;
using Windows.System;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using XamlPath = Microsoft.UI.Xaml.Shapes.Path;

namespace OpenClock.Pages;

public sealed partial class TimersPage : Page
{
    private const double CardMinWidth = 380;
    private const double CardSpacing = 12;
    private const int MaxColumns = 3;
    private const double CardRingSize = 210;
    private const double CardRingStroke = 14;
    private const double CompactRingStroke = 8;

    private readonly Dictionary<Guid, TimerCardView> _cardViews = new();
    private readonly List<Guid> _orderedCardIds = new();
    private readonly HashSet<Guid> _runningTimerIds = new();
    private bool _isRenderingHooked;
    private bool _initialRenderDone;
    private Guid? _compactTimerId;
    private Guid? _previewTimerId;
    private TimeSpan? _previewDuration;
    private string? _previewTimerName;
    private double _compactRingDiameter = 120;
    private int _lastCompactDisplayedSec = -1;
    private bool _isEditMode;
    private bool _isSubscribed;
    private bool _isDialogOpen;
    private int _currentColumnCount;

    public TimersPage()
    {
        InitializeComponent();
        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        SubscribeServices();
        ApplyCompactOverlayMode(AppServices.Current.Window.IsCompactOverlay);
        RebuildCards();
        SyncRenderLoop();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ClearTimerPreview();
        DetachRenderLoop();
        StopAllPulseAnimations();
        UnsubscribeServices();
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        SubscribeServices();
        ApplyCompactOverlayMode(AppServices.Current.Window.IsCompactOverlay);
        RebuildCards();
        SyncRenderLoop();
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        ClearTimerPreview();
        DetachRenderLoop();
        StopAllPulseAnimations();
        UnsubscribeServices();
    }

    private void SubscribeServices()
    {
        if (_isSubscribed)
        {
            return;
        }

        var services = AppServices.Current;
        services.Timers.StateChanged += OnTimersStateChanged;
        services.Timers.TimerCompleted += OnTimerCompleted;
        services.Coordinator.SettingsChanged += OnSettingsChanged;
        services.Window.CompactOverlayChanged += OnCompactOverlayChanged;
        _isSubscribed = true;
    }

    private void UnsubscribeServices()
    {
        if (!_isSubscribed)
        {
            return;
        }

        var services = AppServices.Current;
        services.Timers.StateChanged -= OnTimersStateChanged;
        services.Timers.TimerCompleted -= OnTimerCompleted;
        services.Coordinator.SettingsChanged -= OnSettingsChanged;
        services.Window.CompactOverlayChanged -= OnCompactOverlayChanged;
        _isSubscribed = false;
    }

    private void SyncRenderLoop()
    {
        if (_runningTimerIds.Count > 0 && _isSubscribed)
        {
            if (!_isRenderingHooked)
            {
                CompositionTarget.Rendering += OnCompositionRendering;
                _isRenderingHooked = true;
            }
        }
        else
        {
            DetachRenderLoop();
        }
    }

    private void DetachRenderLoop()
    {
        if (_isRenderingHooked)
        {
            CompositionTarget.Rendering -= OnCompositionRendering;
            _isRenderingHooked = false;
        }
    }

    private void OnCompositionRendering(object? sender, object e)
    {
        UpdateLiveReadouts();
    }

    private void OnTimersStateChanged(object? sender, EventArgs e)
    {
        DispatcherQueue?.TryEnqueue(RebuildCards);
    }

    private void OnTimerCompleted(object? sender, TimerItem timer)
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (!_compactTimerId.HasValue)
            {
                _compactTimerId = timer.Id;
            }

            RebuildCards();
        });
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        DispatcherQueue?.TryEnqueue(UpdateLiveReadouts);
    }

    private void OnCompactOverlayChanged(object? sender, bool isCompact)
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            ApplyCompactOverlayMode(isCompact);
            UpdateCompactOverlayView();
        });
    }

    private void ApplyCompactOverlayMode(bool isCompact)
    {
        NormalRoot.Visibility = isCompact ? Visibility.Collapsed : Visibility.Visible;
        CompactOverlayRoot.Visibility = isCompact ? Visibility.Visible : Visibility.Collapsed;

        if (isCompact)
        {
            UpdateCompactOverlayView();
        }
    }

    private void RebuildCards()
    {
        var items = AppServices.Current.Timers.Items;
        var hasItems = items.Count > 0;

        EditModeToggle.IsEnabled = hasItems;
        if (!hasItems && _isEditMode)
        {
            _isEditMode = false;
            EditModeToggle.IsChecked = false;
            UpdateEditModeIcon();
        }

        EmptyStatePanel.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
        CardsScrollViewer.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;

        var activeIds = new HashSet<Guid>(items.Select(i => i.Id));
        var staleIds = _cardViews.Keys.Where(id => !activeIds.Contains(id)).ToList();
        foreach (var staleId in staleIds)
        {
            if (_cardViews.TryGetValue(staleId, out var staleView))
            {
                staleView.StopPulse();
                CardsGrid.Children.Remove(staleView.RootBorder);
            }

            _cardViews.Remove(staleId);
        }

        _orderedCardIds.Clear();
        _runningTimerIds.Clear();
        var use24Hour = AppServices.Current.Coordinator.Settings.Use24HourFormat;
        var shouldAnimateNew = _initialRenderDone;
        foreach (var item in items)
        {
            _orderedCardIds.Add(item.Id);
            if (item.Status == TimerStatus.Running)
            {
                _runningTimerIds.Add(item.Id);
            }

            var isNew = false;
            if (!_cardViews.TryGetValue(item.Id, out var view))
            {
                view = CreateTimerCardView(item);
                _cardViews[item.Id] = view;
                CardsGrid.Children.Add(view.RootBorder);
                isNew = true;
            }

            ApplyTimerToCardView(view, item, use24Hour);
            if (_previewTimerId == item.Id && _previewDuration.HasValue)
            {
                RenderTimerPreviewOnView(view, item, _previewDuration.Value, _previewTimerName);
            }

            if (isNew && shouldAnimateNew)
            {
                PlayEntranceAnimation(view.RootBorder);
            }
        }

        _initialRenderDone = true;
        LayoutCardsGrid(force: true);
        UpdateCompactOverlayView();
        SyncRenderLoop();
    }

    private void UpdateLiveReadouts()
    {
        var services = AppServices.Current;
        var use24Hour = services.Coordinator.Settings.Use24HourFormat;
        var timers = services.Timers;

        foreach (var id in _runningTimerIds)
        {
            if (_previewTimerId == id || !_cardViews.TryGetValue(id, out var view))
            {
                continue;
            }

            var item = timers.GetById(id);
            if (item is not null && item.Status == TimerStatus.Running)
            {
                UpdateDynamicTimeAndRing(view, item, use24Hour, forceText: false);
            }
        }

        if (CompactOverlayRoot.Visibility == Visibility.Visible)
        {
            UpdateCompactOverlayView(forceText: false);
        }
    }

    private void ApplyTimerPreview(Guid id, TimeSpan duration, string? name)
    {
        _previewTimerId = id;
        _previewDuration = duration;
        _previewTimerName = name;

        var real = AppServices.Current.Timers.GetById(id);
        if (real is not null && _cardViews.TryGetValue(id, out var view))
        {
            RenderTimerPreviewOnView(view, real, duration, name);
        }

        if (CompactOverlayRoot.Visibility == Visibility.Visible && _compactTimerId == id)
        {
            _lastCompactDisplayedSec = -1;
            CompactTimeText.Text = TimeFormatter.FormatDurationTabular(duration);
            if (!string.IsNullOrWhiteSpace(name))
            {
                CompactNameText.Text = name.Trim();
            }
        }
    }

    private static void RenderTimerPreviewOnView(TimerCardView view, TimerItem real, TimeSpan previewDuration, string? previewName)
    {
        var trimmed = previewName?.Trim();
        view.NameText.Text = string.IsNullOrEmpty(trimmed) ? real.Name : trimmed;
        view.LastDisplayedSec = (int)Math.Floor(previewDuration.TotalSeconds);
        view.RemainingText.Text = TimeFormatter.FormatDurationTabular(previewDuration);
        view.EtaRow.Visibility = Visibility.Collapsed;
        view.CompletedBadge.Visibility = Visibility.Collapsed;
        UpdateRingArcGeometry(view.RingArc, CardRingSize, CardRingStroke, previewDuration > TimeSpan.Zero ? 100.0 : 0.0);
    }

    private void ClearTimerPreview()
    {
        var previewId = _previewTimerId;
        _previewTimerId = null;
        _previewDuration = null;
        _previewTimerName = null;

        if (!previewId.HasValue)
        {
            return;
        }

        var real = AppServices.Current.Timers.GetById(previewId.Value);
        if (real is not null && _cardViews.TryGetValue(previewId.Value, out var view))
        {
            view.LastDisplayedSec = -1;
            ApplyTimerToCardView(view, real, AppServices.Current.Coordinator.Settings.Use24HourFormat);
        }

        if (CompactOverlayRoot.Visibility == Visibility.Visible && _compactTimerId == previewId.Value)
        {
            _lastCompactDisplayedSec = -1;
            UpdateCompactOverlayView(forceText: true);
        }
    }

    private void UpdateCompactOverlayView(bool forceText = true)
    {
        var services = AppServices.Current;
        var timer = ResolveCompactTimer();
        if (timer is null)
        {
            CompactNameText.Text = "타이머";
            CompactRingHost.Visibility = Visibility.Collapsed;
            CompactControlsPanel.Visibility = Visibility.Collapsed;
            CompactEmptyText.Visibility = Visibility.Visible;
            return;
        }

        CompactRingHost.Visibility = Visibility.Visible;
        CompactControlsPanel.Visibility = Visibility.Visible;
        CompactEmptyText.Visibility = Visibility.Collapsed;

        CompactNameText.Text = timer.Name;
        var remaining = services.Timers.GetDisplayRemaining(timer);
        var wholeSec = (int)Math.Floor(remaining.TotalSeconds);
        if (forceText || wholeSec != _lastCompactDisplayedSec)
        {
            _lastCompactDisplayedSec = wholeSec;
            CompactTimeText.Text = TimeFormatter.FormatDurationTabular(remaining);
        }

        if (timer.Status == TimerStatus.Completed)
        {
            CompactRingArc.Style = GetStyle("TimerRingArcCompletedStyle");
            UpdateRingArcGeometry(CompactRingArc, _compactRingDiameter, CompactRingStroke, 100.0);
            CompactStatusText.Text = "시간 종료!";
            CompactStatusText.Style = GetStyle("TimerBadgeDangerTextStyle");
            CompactStatusText.FontSize = 10;
            CompactStatusText.Visibility = Visibility.Visible;
            CompactToggleButton.Visibility = Visibility.Collapsed;
            CompactResetButton.Visibility = Visibility.Collapsed;
            CompactDismissButton.Visibility = Visibility.Visible;
        }
        else
        {
            CompactRingArc.Style = GetStyle(timer.Status == TimerStatus.Paused ? "TimerRingArcPausedStyle" : "TimerRingArcNormalStyle");
            UpdateRingArcGeometry(CompactRingArc, _compactRingDiameter, CompactRingStroke, ComputeRingPercent(timer, remaining));

            if (timer.Status == TimerStatus.Running && timer.TargetEndTimeUtc.HasValue)
            {
                var localEnd = timer.TargetEndTimeUtc.Value.ToLocalTime();
                CompactStatusText.Text = TimeFormatter.FormatClockTimeKo(
                    localEnd.Hour,
                    localEnd.Minute,
                    services.Coordinator.Settings.Use24HourFormat);
                CompactStatusText.Style = GetStyle("TimerEtaTextStyle");
                CompactStatusText.FontSize = 10;
                CompactStatusText.Visibility = Visibility.Visible;
            }
            else if (timer.Status == TimerStatus.Paused)
            {
                CompactStatusText.Text = "일시 중지됨";
                CompactStatusText.Style = GetStyle("TimerSubtleCaptionStyle");
                CompactStatusText.FontSize = 10;
                CompactStatusText.Visibility = Visibility.Visible;
            }
            else
            {
                CompactStatusText.Visibility = Visibility.Collapsed;
            }

            CompactToggleButton.Visibility = Visibility.Visible;
            CompactResetButton.Visibility = Visibility.Visible;
            CompactDismissButton.Visibility = Visibility.Collapsed;
            CompactToggleIcon.Glyph = timer.Status == TimerStatus.Running ? "\uE769" : "\uE768";
            var toggleLabel = timer.Status == TimerStatus.Running ? "일시 중지" : "시작";
            ToolTipService.SetToolTip(CompactToggleButton, toggleLabel);
            AutomationProperties.SetName(CompactToggleButton, toggleLabel);
            CompactResetButton.IsEnabled = timer.Status != TimerStatus.Idle || remaining != timer.Duration;
        }
    }

    private TimerItem? ResolveCompactTimer()
    {
        var timers = AppServices.Current.Timers;
        if (_compactTimerId.HasValue)
        {
            var selected = timers.GetById(_compactTimerId.Value);
            if (selected is not null)
            {
                return selected;
            }
        }

        var items = timers.Items;
        var chosen = items.FirstOrDefault(t => t.Status == TimerStatus.Completed)
            ?? items.FirstOrDefault(t => t.Status == TimerStatus.Running)
            ?? items.FirstOrDefault();
        _compactTimerId = chosen?.Id;
        return chosen;
    }

    private TimerCardView CreateTimerCardView(TimerItem item)
    {
        var view = new TimerCardView(item.Id);

        var rootBorder = new Border
        {
            Style = GetStyle("TimerCardNormalStyle"),
            MinHeight = 324,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Tag = item.Id,
        };

        rootBorder.PointerEntered += (_, _) =>
        {
            view.IsHovered = true;
            UpdateCardBorderStyle(view);
        };
        rootBorder.PointerExited += (_, _) =>
        {
            view.IsHovered = false;
            UpdateCardBorderStyle(view);
        };
        rootBorder.Tapped += async (_, e) =>
        {
            if (IsDescendantOfButton(e.OriginalSource as DependencyObject, rootBorder))
            {
                return;
            }

            await ShowTimerDialogAsync(AppServices.Current.Timers.GetById(view.TimerId));
        };

        var cardGrid = new Grid { RowSpacing = 0 };
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Top row: Name + Compact / (Edit & Delete only in Edit mode)
        var headerGrid = new Grid { ColumnSpacing = 4 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var nameText = new TextBlock
        {
            Style = (Style)Application.Current.Resources["ClockCardTitleStyle"],
            FontSize = 14,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(nameText, 0);
        headerGrid.Children.Add(nameText);

        var actionsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var compactBtn = CreateCardIconButton("\uE93A", "항상 위에 유지", "TimerCardIconButtonStyle");
        compactBtn.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) };
        compactBtn.Click += (_, _) => EnterCompactOverlayForTimer(view.TimerId);

        var editBtn = CreateCardIconButton("\uE70F", "타이머 편집", "TimerCardIconButtonStyle");
        editBtn.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) };
        editBtn.Visibility = Visibility.Collapsed;
        editBtn.Opacity = 0;
        editBtn.Click += async (_, _) => await ShowTimerDialogAsync(AppServices.Current.Timers.GetById(view.TimerId));

        var deleteBtn = CreateCardIconButton("\uE74D", "타이머 삭제", "TimerCardDangerIconButtonStyle");
        deleteBtn.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) };
        deleteBtn.Visibility = Visibility.Collapsed;
        deleteBtn.Opacity = 0;
        deleteBtn.Click += (_, _) => DeleteTimerById(view.TimerId);

        actionsPanel.Children.Add(editBtn);
        actionsPanel.Children.Add(deleteBtn);
        actionsPanel.Children.Add(compactBtn);
        Grid.SetColumn(actionsPanel, 1);
        headerGrid.Children.Add(actionsPanel);
        Grid.SetRow(headerGrid, 0);
        cardGrid.Children.Add(headerGrid);

        // Middle: 210px Circular Ring (14px stroke) + tabular digits
        var ringHost = new Grid
        {
            Width = CardRingSize,
            Height = CardRingSize,
            Margin = new Thickness(0, -10, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var ringTrack = new Ellipse
        {
            Width = CardRingSize,
            Height = CardRingSize,
            StrokeThickness = CardRingStroke,
            Style = GetStyle("TimerRingTrackEllipseStyle"),
        };
        var ringArc = new XamlPath
        {
            Width = CardRingSize,
            Height = CardRingSize,
            StrokeThickness = CardRingStroke,
            Style = GetStyle("TimerRingArcNormalStyle"),
        };
        UpdateRingArcGeometry(ringArc, CardRingSize, CardRingStroke, 100.0);
        ringHost.Children.Add(ringTrack);
        ringHost.Children.Add(ringArc);

        var centerStack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 2,
        };

        var etaRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 4,
            Visibility = Visibility.Collapsed,
        };
        var etaIcon = new FontIcon
        {
            Style = GetStyle("TimerEtaIconStyle"),
            Glyph = "\uEA8F",
            VerticalAlignment = VerticalAlignment.Center,
        };
        var etaText = new TextBlock
        {
            Style = GetStyle("TimerEtaTextStyle"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        etaRow.Children.Add(etaIcon);
        etaRow.Children.Add(etaText);

        var completedBadge = new TextBlock
        {
            Text = "시간 종료!",
            Style = GetStyle("TimerBadgeDangerTextStyle"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };

        var remainingText = new TextBlock
        {
            Style = (Style)Application.Current.Resources["ClockTabularTextStyle"],
            FontSize = 40,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Margin = new Thickness(0, -8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };
        Typography.SetNumeralStyle(remainingText, FontNumeralStyle.Lining);

        centerStack.Children.Add(etaRow);
        centerStack.Children.Add(completedBadge);
        centerStack.Children.Add(remainingText);
        ringHost.Children.Add(centerStack);
        Grid.SetRow(ringHost, 1);
        cardGrid.Children.Add(ringHost);

        // Bottom controls (Win11 Clock calm silhouette: 32px Play + 32px Reset; +1분 shown while active/paused)
        var normalControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 12,
        };

        var addOneMinBtn = new Button
        {
            Content = "+1분",
            Style = GetStyle("TimerPillButtonStyle"),
            Visibility = Visibility.Collapsed,
        };
        ToolTipService.SetToolTip(addOneMinBtn, "1분 추가");
        AutomationProperties.SetName(addOneMinBtn, "1분 추가");
        addOneMinBtn.Click += (_, _) => OnAddOneMinuteClicked(view.TimerId);

        var startPauseIcon = new FontIcon
        {
            FontFamily = (FontFamily)Application.Current.Resources["ClockIconFontFamily"],
            FontSize = 12,
            Glyph = "\uE768",
        };
        var startPauseBtn = new Button
        {
            Content = startPauseIcon,
            Style = GetStyle("TimerAccentCircleButtonStyle"),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(),
        };
        ToolTipService.SetToolTip(startPauseBtn, "시작");
        AutomationProperties.SetName(startPauseBtn, "시작");
        startPauseBtn.Click += (_, _) =>
        {
            PlayPopAnimation(startPauseBtn);
            OnToggleTimerClicked(view.TimerId);
        };

        var resetBtn = new Button
        {
            Content = new FontIcon
            {
                FontFamily = (FontFamily)Application.Current.Resources["ClockIconFontFamily"],
                FontSize = 12,
                Glyph = "\uE72C",
            },
            Style = GetStyle("TimerSecondaryCircleButtonStyle"),
        };
        ToolTipService.SetToolTip(resetBtn, "초기화");
        AutomationProperties.SetName(resetBtn, "초기화");
        resetBtn.Click += (_, _) => OnResetTimerClicked(view.TimerId);

        normalControls.Children.Add(addOneMinBtn);
        normalControls.Children.Add(startPauseBtn);
        normalControls.Children.Add(resetBtn);

        var completedControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 10,
            Visibility = Visibility.Collapsed,
        };

        var completedAddOneBtn = new Button
        {
            Content = "+1분",
            Style = GetStyle("TimerPillButtonStyle"),
        };
        ToolTipService.SetToolTip(completedAddOneBtn, "1분 추가하고 다시 시작");
        AutomationProperties.SetName(completedAddOneBtn, "1분 추가하고 다시 시작");
        completedAddOneBtn.Click += (_, _) => OnAddOneMinuteClicked(view.TimerId);

        var dismissBtn = new Button
        {
            Content = "끄기",
            Style = GetStyle("TimerDismissPillButtonStyle"),
        };
        ToolTipService.SetToolTip(dismissBtn, "알림 끄기");
        AutomationProperties.SetName(dismissBtn, "알림 끄기");
        dismissBtn.Click += (_, _) => OnDismissTimerClicked(view.TimerId);

        completedControls.Children.Add(completedAddOneBtn);
        completedControls.Children.Add(dismissBtn);

        var footerHost = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
        footerHost.Children.Add(normalControls);
        footerHost.Children.Add(completedControls);
        Grid.SetRow(footerHost, 2);
        cardGrid.Children.Add(footerHost);

        rootBorder.Child = cardGrid;

        view.RootBorder = rootBorder;
        view.NameText = nameText;
        view.CompactButton = compactBtn;
        view.EditButton = editBtn;
        view.DeleteButton = deleteBtn;
        view.RingArc = ringArc;
        view.EtaRow = etaRow;
        view.EtaText = etaText;
        view.CompletedBadge = completedBadge;
        view.RemainingText = remainingText;
        view.NormalControls = normalControls;
        view.CompletedControls = completedControls;
        view.AddOneMinButton = addOneMinBtn;
        view.StartPauseButton = startPauseBtn;
        view.StartPauseIcon = startPauseIcon;
        view.ResetButton = resetBtn;
        return view;
    }

    private void ApplyTimerToCardView(TimerCardView view, TimerItem item, bool use24Hour)
    {
        view.Status = item.Status;
        view.NameText.Text = item.Name;
        ApplyEditModeToCard(view);
        UpdateCardBorderStyle(view);

        var isCompleted = item.Status == TimerStatus.Completed;
        view.NormalControls.Visibility = isCompleted ? Visibility.Collapsed : Visibility.Visible;
        view.CompletedControls.Visibility = isCompleted ? Visibility.Visible : Visibility.Collapsed;
        view.CompletedBadge.Visibility = isCompleted ? Visibility.Visible : Visibility.Collapsed;

        if (isCompleted)
        {
            view.RingArc.Style = GetStyle("TimerRingArcCompletedStyle");
            UpdateRingArcGeometry(view.RingArc, CardRingSize, CardRingStroke, 100.0);
            view.EtaRow.Visibility = Visibility.Collapsed;
            view.RemainingText.Text = "00:00:00";
            view.StartPulse();
        }
        else
        {
            view.StopPulse();
            view.RingArc.Style = GetStyle(item.Status == TimerStatus.Paused ? "TimerRingArcPausedStyle" : "TimerRingArcNormalStyle");
            view.AddOneMinButton.Visibility = item.Status == TimerStatus.Idle ? Visibility.Collapsed : Visibility.Visible;
            view.StartPauseIcon.Glyph = item.Status == TimerStatus.Running ? "\uE769" : "\uE768";
            var actionLabel = item.Status == TimerStatus.Running ? "일시 중지" : "시작";
            ToolTipService.SetToolTip(view.StartPauseButton, actionLabel);
            AutomationProperties.SetName(view.StartPauseButton, actionLabel);
            UpdateDynamicTimeAndRing(view, item, use24Hour, forceText: true);
        }
    }

    private void ApplyEditModeToCard(TimerCardView view)
    {
        if (_isEditMode)
        {
            view.EditButton.Visibility = Visibility.Visible;
            view.DeleteButton.Visibility = Visibility.Visible;
            view.EditButton.Opacity = 1;
            view.DeleteButton.Opacity = 1;
            view.CompactButton.Opacity = 0;
            view.CompactButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            view.CompactButton.Visibility = Visibility.Visible;
            view.CompactButton.Opacity = 1;
            view.EditButton.Opacity = 0;
            view.DeleteButton.Opacity = 0;
            view.EditButton.Visibility = Visibility.Collapsed;
            view.DeleteButton.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateDynamicTimeAndRing(TimerCardView view, TimerItem item, bool use24Hour, bool forceText)
    {
        var remaining = AppServices.Current.Timers.GetDisplayRemaining(item);
        var wholeSec = (int)Math.Floor(remaining.TotalSeconds);
        if (forceText || wholeSec != view.LastDisplayedSec)
        {
            view.LastDisplayedSec = wholeSec;
            view.RemainingText.Text = TimeFormatter.FormatDurationTabular(remaining);
            if (item.Status == TimerStatus.Running && item.TargetEndTimeUtc.HasValue)
            {
                var localEnd = item.TargetEndTimeUtc.Value.ToLocalTime();
                view.EtaText.Text = TimeFormatter.FormatClockTimeKo(localEnd.Hour, localEnd.Minute, use24Hour);
                view.EtaRow.Visibility = Visibility.Visible;
            }
            else
            {
                view.EtaRow.Visibility = Visibility.Collapsed;
            }
        }

        UpdateRingArcGeometry(view.RingArc, CardRingSize, CardRingStroke, ComputeRingPercent(item, remaining));
        view.ResetButton.IsEnabled = item.Status != TimerStatus.Idle || remaining != item.Duration;
    }

    private void UpdateCardBorderStyle(TimerCardView view)
    {
        if (view.Status == TimerStatus.Completed)
        {
            view.RootBorder.Style = GetStyle("TimerCardCompletedStyle");
        }
        else if (view.IsHovered)
        {
            view.RootBorder.Style = GetStyle("TimerCardHoverStyle");
        }
        else
        {
            view.RootBorder.Style = GetStyle("TimerCardNormalStyle");
        }
    }

    private void OnCardsHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        LayoutCardsGrid(force: false);
    }

    private void LayoutCardsGrid(bool force)
    {
        var hostWidth = CardsScrollViewer.ActualWidth;
        if (hostWidth <= 0)
        {
            hostWidth = ActualWidth > 0 ? ActualWidth : 996;
        }

        var isWide = hostWidth >= 720;
        var targetPad = isWide ? new Thickness(56, 51, 58, 88) : new Thickness(20, 44, 20, 88);
        if (CardsGrid.Padding != targetPad)
        {
            CardsGrid.Padding = targetPad;
        }

        var width = hostWidth - targetPad.Left - targetPad.Right;
        if (width <= 0)
        {
            width = 884;
        }

        var cols = Math.Clamp((int)Math.Floor((width + CardSpacing) / (CardMinWidth + CardSpacing)), 1, MaxColumns);
        if (!force && cols == _currentColumnCount)
        {
            return;
        }

        _currentColumnCount = cols;
        CardsGrid.ColumnSpacing = CardSpacing;
        CardsGrid.RowSpacing = CardSpacing;

        CardsGrid.ColumnDefinitions.Clear();
        for (var c = 0; c < cols; c++)
        {
            CardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        var totalRows = (_orderedCardIds.Count + cols - 1) / cols;
        CardsGrid.RowDefinitions.Clear();
        for (var r = 0; r < totalRows; r++)
        {
            CardsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (var i = 0; i < _orderedCardIds.Count; i++)
        {
            if (_cardViews.TryGetValue(_orderedCardIds[i], out var view))
            {
                Grid.SetColumn(view.RootBorder, i % cols);
                Grid.SetRow(view.RootBorder, i / cols);
            }
        }
    }

    private void OnToggleTimerClicked(Guid id)
    {
        var timers = AppServices.Current.Timers;
        var item = timers.GetById(id);
        if (item is null)
        {
            return;
        }

        if (item.Status == TimerStatus.Running)
        {
            timers.Pause(id);
        }
        else
        {
            timers.Start(id);
        }
    }

    private void OnResetTimerClicked(Guid id)
    {
        StopAudioIfTimerCompleted(id);
        AppServices.Current.Timers.Reset(id);
    }

    private void OnAddOneMinuteClicked(Guid id)
    {
        StopAudioIfTimerCompleted(id);
        AppServices.Current.Timers.AddOneMinute(id);
    }

    private void OnDismissTimerClicked(Guid id)
    {
        AppServices.Current.Audio.Stop();
        AppServices.Current.Timers.DismissCompleted(id);
    }

    private void DeleteTimerById(Guid id)
    {
        StopAudioIfTimerCompleted(id);
        if (_compactTimerId == id)
        {
            _compactTimerId = null;
        }

        AppServices.Current.Timers.DeleteTimer(id);
    }

    private static void StopAudioIfTimerCompleted(Guid id)
    {
        var item = AppServices.Current.Timers.GetById(id);
        if (item?.Status == TimerStatus.Completed)
        {
            AppServices.Current.Audio.Stop();
        }
    }

    private void EnterCompactOverlayForTimer(Guid id)
    {
        _compactTimerId = id;
        AppServices.Current.Window.EnterCompactOverlay(240, 240);
    }

    private void OnCompactRingHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var dim = Math.Clamp(Math.Min(e.NewSize.Width, e.NewSize.Height) - 6, 84, 240);
        _compactRingDiameter = dim;
        CompactRingTrack.Width = dim;
        CompactRingTrack.Height = dim;
        CompactRingArc.Width = dim;
        CompactRingArc.Height = dim;
        CompactTimeText.FontSize = Math.Clamp(dim * 0.165, 16, 36);
        UpdateCompactOverlayView();
    }

    private void OnCompactToggleClick(object sender, RoutedEventArgs e)
    {
        var target = ResolveCompactTimer();
        if (target is not null)
        {
            OnToggleTimerClicked(target.Id);
        }
    }

    private void OnCompactResetClick(object sender, RoutedEventArgs e)
    {
        var target = ResolveCompactTimer();
        if (target is not null)
        {
            OnResetTimerClicked(target.Id);
        }
    }

    private void OnCompactAddOneMinClick(object sender, RoutedEventArgs e)
    {
        var target = ResolveCompactTimer();
        if (target is not null)
        {
            OnAddOneMinuteClicked(target.Id);
        }
    }

    private void OnCompactDismissClick(object sender, RoutedEventArgs e)
    {
        var target = ResolveCompactTimer();
        if (target is not null)
        {
            OnDismissTimerClicked(target.Id);
        }
    }

    private void OnEditModeToggled(object sender, RoutedEventArgs e)
    {
        _isEditMode = EditModeToggle.IsChecked == true;
        UpdateEditModeIcon();
        foreach (var view in _cardViews.Values)
        {
            ApplyEditModeToCard(view);
        }
    }

    private void UpdateEditModeIcon()
    {
        EditModeIcon.Glyph = _isEditMode ? "\uE73E" : "\uE70F";
        var label = _isEditMode ? "편집 완료" : "타이머 편집";
        ToolTipService.SetToolTip(EditModeToggle, label);
        AutomationProperties.SetName(EditModeToggle, label);
    }

    private async void OnAddTimerClick(object sender, RoutedEventArgs e)
    {
        await ShowTimerDialogAsync(existing: null);
    }

    private async Task ShowTimerDialogAsync(TimerItem? existing)
    {
        if (_isDialogOpen || XamlRoot is null)
        {
            return;
        }

        _isDialogOpen = true;
        var isPreviewing = false;
        var saved = false;

        try
        {
            var services = AppServices.Current;
            var isEdit = existing is not null;

            // Synchronous picker setup BEFORE ShowAsync (zero Loaded race).
            var durationPicker = new DurationPicker();
            var initialDuration = existing?.Duration ?? TimeSpan.Zero;
            durationPicker.SetDuration(initialDuration);

            var errorText = new TextBlock
            {
                Text = "00:00:00보다 긴 시간을 선택하세요.",
                Style = GetStyle("TimerErrorTextStyle"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Visibility = Visibility.Collapsed,
            };

            // Hook live cancel-safe background preview after nameBox is created.
            durationPicker.DurationChanged += (_, d) =>
            {
                if (d > TimeSpan.Zero)
                {
                    errorText.Visibility = Visibility.Collapsed;
                }
            };

            // Header row: title + optional trash button when editing
            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleText = new TextBlock
            {
                Text = isEdit ? "타이머 편집" : "새 타이머 추가",
                Style = (Style)Application.Current.Resources["ClockCardTitleStyle"],
                FontSize = 18,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(titleText, 0);
            headerGrid.Children.Add(titleText);

            var dialog = new ContentDialog
            {
                Style = GetStyle("TimerDialogSurfaceStyle"),
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
            };

            if (isEdit)
            {
                var trashBtn = CreateCardIconButton("\uE74D", "타이머 삭제", "TimerCardDangerIconButtonStyle");
                trashBtn.Click += (_, _) =>
                {
                    DeleteTimerById(existing!.Id);
                    dialog.Hide();
                };
                Grid.SetColumn(trashBtn, 1);
                headerGrid.Children.Add(trashBtn);
            }

            // Inline icon + TextBox (no bulky stacked label)
            var nameBox = new TextBox
            {
                PlaceholderText = $"타이머({services.Timers.Items.Count + 1})",
                Text = existing?.Name ?? string.Empty,
                MaxLength = 60,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetName(nameBox, "타이머 이름");
            durationPicker.DurationChanged += (_, d) =>
            {
                if (isEdit && !saved)
                {
                    ApplyTimerPreview(existing!.Id, d, nameBox.Text);
                }
            };
            nameBox.TextChanged += (_, _) =>
            {
                if (isEdit && !saved)
                {
                    ApplyTimerPreview(existing!.Id, durationPicker.GetCurrentDuration(), nameBox.Text);
                }
            };
            var nameRow = CreateInlineFieldRow("\uE70F", nameBox);

            // Inline icon + Sound ComboBox + compact Preview button
            var soundCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetName(soundCombo, "알림음");
            var selectedSoundId = SoundCatalog.NormalizeId(
                existing?.SoundId ?? services.Coordinator.Settings.DefaultTimerSoundId,
                SoundCatalog.DefaultTimerSoundId);
            foreach (var sound in SoundCatalog.All)
            {
                var item = new ComboBoxItem
                {
                    Content = sound.DisplayNameKo,
                    Tag = sound.Id,
                };
                soundCombo.Items.Add(item);
                if (string.Equals(sound.Id, selectedSoundId, StringComparison.OrdinalIgnoreCase))
                {
                    soundCombo.SelectedItem = item;
                }
            }

            if (soundCombo.SelectedItem is null && soundCombo.Items.Count > 0)
            {
                soundCombo.SelectedIndex = 0;
            }

            var previewIcon = new FontIcon
            {
                FontFamily = (FontFamily)Application.Current.Resources["ClockIconFontFamily"],
                FontSize = 11,
                Glyph = "\uE768",
            };
            var previewBtn = new Button
            {
                Content = previewIcon,
                Style = GetStyle("TimerSecondaryCircleButtonStyle"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTipService.SetToolTip(previewBtn, "미리 듣기");
            AutomationProperties.SetName(previewBtn, "미리 듣기");

            previewBtn.Click += (_, _) =>
            {
                if (isPreviewing)
                {
                    services.Audio.Stop();
                    isPreviewing = false;
                    previewIcon.Glyph = "\uE768";
                    ToolTipService.SetToolTip(previewBtn, "미리 듣기");
                    AutomationProperties.SetName(previewBtn, "미리 듣기");
                }
                else
                {
                    services.Audio.PlayPreview(GetSelectedSoundId(soundCombo));
                    isPreviewing = true;
                    previewIcon.Glyph = "\uE769";
                    ToolTipService.SetToolTip(previewBtn, "중지");
                    AutomationProperties.SetName(previewBtn, "중지");
                }
            };

            soundCombo.SelectionChanged += (_, _) =>
            {
                if (isPreviewing)
                {
                    services.Audio.Stop();
                    isPreviewing = false;
                    previewIcon.Glyph = "\uE768";
                    ToolTipService.SetToolTip(previewBtn, "미리 듣기");
                    AutomationProperties.SetName(previewBtn, "미리 듣기");
                }
            };

            var soundControl = new Grid { ColumnSpacing = 6 };
            soundControl.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            soundControl.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(soundCombo, 0);
            Grid.SetColumn(previewBtn, 1);
            soundControl.Children.Add(soundCombo);
            soundControl.Children.Add(previewBtn);
            var soundRow = CreateInlineFieldRow("\uEC4F", soundControl);

            // Compact Win11 footer buttons (140×33, r=4, 8px gap, left glyphs)
            var saveBtn = new Button
            {
                Style = GetStyle("TimerDialogSaveButtonStyle"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = CreateButtonIconLabel("\uE74E", "저장"),
            };
            AutomationProperties.SetName(saveBtn, "저장");

            var cancelBtn = new Button
            {
                Style = GetStyle("TimerDialogCancelButtonStyle"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = CreateButtonIconLabel("\uE711", "취소"),
            };
            AutomationProperties.SetName(cancelBtn, "취소");

            var footerGrid = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 12, 0, 0) };
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(saveBtn, 0);
            Grid.SetColumn(cancelBtn, 1);
            footerGrid.Children.Add(saveBtn);
            footerGrid.Children.Add(cancelBtn);

            // Balanced for taller 154px single-row dial (74px middle band).
            var contentStack = new StackPanel
            {
                Spacing = 12,
                Width = 290,
                Margin = new Thickness(0, -4, 0, 0),
                Children =
                {
                    headerGrid,
                    durationPicker,
                    errorText,
                    nameRow,
                    soundRow,
                    footerGrid,
                },
            };

            dialog.Content = contentStack;

            bool TrySave()
            {
                // Always read live displayed picker text directly — zero Loaded-race caching.
                var duration = durationPicker.GetCurrentDuration();
                if (duration <= TimeSpan.Zero)
                {
                    errorText.Visibility = Visibility.Visible;
                    return false;
                }

                errorText.Visibility = Visibility.Collapsed;
                var soundId = GetSelectedSoundId(soundCombo);
                var rawName = nameBox.Text?.Trim();
                var finalName = string.IsNullOrEmpty(rawName)
                    ? (isEdit ? existing!.Name : $"타이머({services.Timers.Items.Count + 1})")
                    : rawName;

                if (isEdit)
                {
                    _previewTimerId = null;
                    _previewDuration = null;
                    _previewTimerName = null;
                    StopAudioIfTimerCompleted(existing!.Id);
                    services.Timers.UpdateTimer(existing.Id, finalName, duration, soundId, resetRemaining: true);
                }
                else
                {
                    services.Timers.AddTimer(finalName, duration, soundId, autoStart: false);
                }

                return true;
            }

            saveBtn.Click += (_, _) =>
            {
                if (saved)
                {
                    return;
                }

                if (TrySave())
                {
                    saved = true;
                    dialog.Hide();
                }
            };

            cancelBtn.Click += (_, _) => dialog.Hide();

            nameBox.KeyDown += (_, ke) =>
            {
                if (ke.Key == VirtualKey.Enter)
                {
                    ke.Handled = true;
                    if (!saved && TrySave())
                    {
                        saved = true;
                        dialog.Hide();
                    }
                }
            };

            EventHandler? playbackChangedHandler = null;
            playbackChangedHandler = (_, _) =>
            {
                DispatcherQueue?.TryEnqueue(() =>
                {
                    if (!services.Audio.IsPlaying && isPreviewing)
                    {
                        isPreviewing = false;
                        previewIcon.Glyph = "\uE768";
                        ToolTipService.SetToolTip(previewBtn, "미리 듣기");
                        AutomationProperties.SetName(previewBtn, "미리 듣기");
                    }
                });
            };
            services.Audio.PlaybackStateChanged += playbackChangedHandler;

            dialog.Closed += (_, _) =>
            {
                services.Audio.PlaybackStateChanged -= playbackChangedHandler;
                if (isPreviewing)
                {
                    services.Audio.Stop();
                    isPreviewing = false;
                }

                ClearTimerPreview();
            };

            await dialog.ShowAsync();
        }
        finally
        {
            ClearTimerPreview();
            if (isPreviewing)
            {
                AppServices.Current.Audio.Stop();
            }

            _isDialogOpen = false;
        }
    }

    private Grid CreateInlineFieldRow(string glyph, FrameworkElement field)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = new FontIcon
        {
            Style = GetStyle("TimerDialogInlineIconStyle"),
            Glyph = glyph,
        };
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(field, 1);
        row.Children.Add(icon);
        row.Children.Add(field);
        return row;
    }

    private static StackPanel CreateButtonIconLabel(string glyph, string label) => new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 6,
        VerticalAlignment = VerticalAlignment.Center,
        Children =
        {
            new FontIcon
            {
                FontFamily = (FontFamily)Application.Current.Resources["ClockIconFontFamily"],
                FontSize = 13,
                Glyph = glyph,
                VerticalAlignment = VerticalAlignment.Center,
            },
            new TextBlock
            {
                Text = label,
                VerticalAlignment = VerticalAlignment.Center,
            },
        },
    };

    private static void PlayEntranceAnimation(FrameworkElement element)
    {
        var translate = new TranslateTransform { Y = 12 };
        element.RenderTransform = translate;
        element.Opacity = 0;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = new Duration(TimeSpan.FromMilliseconds(180)), EasingFunction = ease };
        var slide = new DoubleAnimation { From = 12, To = 0, Duration = new Duration(TimeSpan.FromMilliseconds(200)), EasingFunction = ease };
        Storyboard.SetTarget(fade, element);
        Storyboard.SetTargetProperty(fade, "Opacity");
        Storyboard.SetTarget(slide, translate);
        Storyboard.SetTargetProperty(slide, "Y");

        var sb = new Storyboard();
        sb.Children.Add(fade);
        sb.Children.Add(slide);
        sb.Begin();
    }

    private static void PlayPopAnimation(FrameworkElement element)
    {
        if (element.RenderTransform is not ScaleTransform scale)
        {
            scale = new ScaleTransform();
            element.RenderTransformOrigin = new Point(0.5, 0.5);
            element.RenderTransform = scale;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var ax = new DoubleAnimation { From = 0.84, To = 1.0, Duration = new Duration(TimeSpan.FromMilliseconds(140)), EasingFunction = ease };
        var ay = new DoubleAnimation { From = 0.84, To = 1.0, Duration = new Duration(TimeSpan.FromMilliseconds(140)), EasingFunction = ease };
        Storyboard.SetTarget(ax, scale);
        Storyboard.SetTargetProperty(ax, "ScaleX");
        Storyboard.SetTarget(ay, scale);
        Storyboard.SetTargetProperty(ay, "ScaleY");

        var sb = new Storyboard();
        sb.Children.Add(ax);
        sb.Children.Add(ay);
        sb.Begin();
    }

    private void StopAllPulseAnimations()
    {
        foreach (var view in _cardViews.Values)
        {
            view.StopPulse();
        }
    }

    private static string GetSelectedSoundId(ComboBox combo)
    {
        if (combo.SelectedItem is ComboBoxItem item && item.Tag is string id)
        {
            return id;
        }

        return SoundCatalog.DefaultTimerSoundId;
    }

    private static double ComputeRingPercent(TimerItem item, TimeSpan remaining)
    {
        if (item.Duration <= TimeSpan.Zero)
        {
            return item.Status == TimerStatus.Completed ? 100.0 : 0.0;
        }

        return Math.Clamp((remaining.TotalMilliseconds / item.Duration.TotalMilliseconds) * 100.0, 0.0, 100.0);
    }

    private static void UpdateRingArcGeometry(XamlPath arcPath, double diameter, double strokeThickness, double percent)
    {
        var clamped = Math.Clamp(percent, 0.0, 100.0);
        if (clamped <= 0.05)
        {
            arcPath.Data = null;
            arcPath.Visibility = Visibility.Collapsed;
            return;
        }

        arcPath.Visibility = Visibility.Visible;
        var center = diameter / 2.0;
        var radius = Math.Max(1.0, (diameter - strokeThickness) / 2.0);

        if (clamped >= 99.95)
        {
            arcPath.Data = new EllipseGeometry
            {
                Center = new Point(center, center),
                RadiusX = radius,
                RadiusY = radius,
            };
            return;
        }

        var angleDeg = clamped * 3.6;
        var endRad = (-90.0 + angleDeg) * (Math.PI / 180.0);
        var startPoint = new Point(center, center - radius);
        var endPoint = new Point(center + (radius * Math.Cos(endRad)), center + (radius * Math.Sin(endRad)));

        var segment = new ArcSegment
        {
            Point = endPoint,
            Size = new Size(radius, radius),
            IsLargeArc = angleDeg > 180.0,
            SweepDirection = SweepDirection.Clockwise,
        };
        var figure = new PathFigure
        {
            StartPoint = startPoint,
            IsClosed = false,
        };
        figure.Segments.Add(segment);

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        arcPath.Data = geometry;
    }

    private Button CreateCardIconButton(string glyph, string tooltip, string styleKey)
    {
        var btn = new Button
        {
            Style = GetStyle(styleKey),
            Content = new FontIcon
            {
                FontFamily = (FontFamily)Application.Current.Resources["ClockIconFontFamily"],
                FontSize = 13,
                Glyph = glyph,
            },
        };
        ToolTipService.SetToolTip(btn, tooltip);
        AutomationProperties.SetName(btn, tooltip);
        return btn;
    }

    private Style GetStyle(string key) => (Style)Resources[key];

    private static bool IsDescendantOfButton(DependencyObject? element, DependencyObject boundary)
    {
        var current = element;
        while (current is not null && !ReferenceEquals(current, boundary))
        {
            if (current is Button)
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private sealed class TimerCardView
    {
        private Storyboard? _pulseStoryboard;

        public Guid TimerId { get; }
        public TimerStatus Status { get; set; }
        public bool IsHovered { get; set; }
        public int LastDisplayedSec { get; set; } = -1;

        public Border RootBorder { get; set; } = null!;
        public TextBlock NameText { get; set; } = null!;
        public Button CompactButton { get; set; } = null!;
        public Button EditButton { get; set; } = null!;
        public Button DeleteButton { get; set; } = null!;
        public XamlPath RingArc { get; set; } = null!;
        public StackPanel EtaRow { get; set; } = null!;
        public TextBlock EtaText { get; set; } = null!;
        public TextBlock CompletedBadge { get; set; } = null!;
        public TextBlock RemainingText { get; set; } = null!;
        public StackPanel NormalControls { get; set; } = null!;
        public StackPanel CompletedControls { get; set; } = null!;
        public Button AddOneMinButton { get; set; } = null!;
        public Button StartPauseButton { get; set; } = null!;
        public FontIcon StartPauseIcon { get; set; } = null!;
        public Button ResetButton { get; set; } = null!;

        public TimerCardView(Guid timerId)
        {
            TimerId = timerId;
        }

        public void StartPulse()
        {
            if (_pulseStoryboard is not null)
            {
                return;
            }

            var anim = new DoubleAnimation
            {
                From = 1.0,
                To = 0.48,
                Duration = new Duration(TimeSpan.FromMilliseconds(650)),
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            };
            Storyboard.SetTarget(anim, RingArc);
            Storyboard.SetTargetProperty(anim, "Opacity");

            _pulseStoryboard = new Storyboard();
            _pulseStoryboard.Children.Add(anim);
            _pulseStoryboard.Begin();
        }

        public void StopPulse()
        {
            if (_pulseStoryboard is not null)
            {
                _pulseStoryboard.Stop();
                _pulseStoryboard = null;
                RingArc.Opacity = 1.0;
            }
        }
    }
}
