using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using OpenClock.Controls;
using OpenClock.Core.Formatting;
using OpenClock.Core.Models;
using OpenClock.Core.Services;
using OpenClock.Services;
using Windows.System;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace OpenClock.Pages;

public sealed partial class AlarmsPage : Page
{
    private const double CardMinWidth = 380;
    private const double CardSpacing = 12;
    private const int MaxColumns = 3;

    private static readonly DayOfWeek[] WeekDaysOrder =
    {
        DayOfWeek.Sunday,
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday,
        DayOfWeek.Saturday,
    };

    private static readonly int[] SnoozeOptionsMinutes = { 5, 10, 15, 20, 30 };

    private readonly Dictionary<Guid, AlarmCardView> _cardViews = new();
    private readonly List<Guid> _orderedCardIds = new();
    private readonly HashSet<Guid> _ringingAlarmIds = new();
    private DispatcherQueueTimer? _etaRefreshTimer;
    private Guid? _previewAlarmId;
    private int _previewHour24;
    private int _previewMinute;
    private HashSet<DayOfWeek>? _previewRepeatDays;
    private string? _previewAlarmName;
    private bool _isEditMode;
    private bool _isSubscribed;
    private bool _isDialogOpen;
    private bool _initialRenderDone;
    private int _currentColumnCount;

    public AlarmsPage()
    {
        InitializeComponent();
        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        SubscribeServices();
        StartEtaRefreshTimer();
        RebuildCards();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ClearAlarmPreview();
        StopEtaRefreshTimer();
        StopAllPulseAnimations();
        UnsubscribeServices();
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        SubscribeServices();
        StartEtaRefreshTimer();
        RebuildCards();
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        ClearAlarmPreview();
        StopEtaRefreshTimer();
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
        services.Alarms.StateChanged += OnAlarmsStateChanged;
        services.Alarms.AlarmTriggered += OnAlarmTriggered;
        services.Coordinator.SettingsChanged += OnSettingsChanged;
        services.Notifications.ActionInvoked += OnNotificationActionInvoked;
        _isSubscribed = true;
    }

    private void UnsubscribeServices()
    {
        if (!_isSubscribed)
        {
            return;
        }

        var services = AppServices.Current;
        services.Alarms.StateChanged -= OnAlarmsStateChanged;
        services.Alarms.AlarmTriggered -= OnAlarmTriggered;
        services.Coordinator.SettingsChanged -= OnSettingsChanged;
        services.Notifications.ActionInvoked -= OnNotificationActionInvoked;
        _isSubscribed = false;
    }

    private void StartEtaRefreshTimer()
    {
        if (_etaRefreshTimer is not null)
        {
            if (!_etaRefreshTimer.IsRunning)
            {
                _etaRefreshTimer.Start();
            }

            return;
        }

        var dq = DispatcherQueue;
        if (dq is null)
        {
            return;
        }

        _etaRefreshTimer = dq.CreateTimer();
        _etaRefreshTimer.Interval = TimeSpan.FromSeconds(15);
        _etaRefreshTimer.IsRepeating = true;
        _etaRefreshTimer.Tick += OnEtaRefreshTick;
        _etaRefreshTimer.Start();
    }

    private void StopEtaRefreshTimer()
    {
        if (_etaRefreshTimer is not null)
        {
            _etaRefreshTimer.Stop();
            _etaRefreshTimer.Tick -= OnEtaRefreshTick;
            _etaRefreshTimer = null;
        }
    }

    private void OnAlarmsStateChanged(object? sender, EventArgs e)
    {
        DispatcherQueue?.TryEnqueue(RebuildCards);
    }

    private void OnAlarmTriggered(object? sender, AlarmTriggeredEventArgs args)
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            _ringingAlarmIds.Add(args.Alarm.Id);
            RebuildCards();
        });
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        DispatcherQueue?.TryEnqueue(RebuildCards);
    }

    private void OnNotificationActionInvoked(object? sender, NotificationActionEventArgs args)
    {
        if (!string.Equals(args.Kind, "alarm", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        DispatcherQueue?.TryEnqueue(() =>
        {
            _ringingAlarmIds.Remove(args.ItemId);
            RebuildCards();
        });
    }

    private void OnEtaRefreshTick(DispatcherQueueTimer sender, object args)
    {
        var alarms = AppServices.Current.Alarms;
        foreach (var id in _orderedCardIds)
        {
            if (_previewAlarmId == id || !_cardViews.TryGetValue(id, out var view) || _ringingAlarmIds.Contains(id))
            {
                continue;
            }

            var item = alarms.GetById(id);
            if (item is not null)
            {
                view.EtaText.Text = alarms.FormatTimeUntilTriggerKo(item);
            }
        }
    }

    private AlarmItem BuildPreviewAlarmItem(AlarmItem real)
    {
        var clone = real.Clone();
        clone.Hour24 = _previewHour24;
        clone.Minute = _previewMinute;
        if (_previewRepeatDays is not null)
        {
            clone.RepeatDays = _previewRepeatDays.ToList();
        }

        var trimmed = _previewAlarmName?.Trim();
        if (!string.IsNullOrEmpty(trimmed))
        {
            clone.Name = trimmed;
        }

        clone.IsEnabled = true;
        return clone;
    }

    private void ApplyAlarmPreview(Guid id, int hour24, int minute, IReadOnlyCollection<DayOfWeek> repeatDays, string? name)
    {
        _previewAlarmId = id;
        _previewHour24 = Math.Clamp(hour24, 0, 23);
        _previewMinute = Math.Clamp(minute, 0, 59);
        _previewRepeatDays = new HashSet<DayOfWeek>(repeatDays);
        _previewAlarmName = name;

        var real = AppServices.Current.Alarms.GetById(id);
        if (real is not null && _cardViews.TryGetValue(id, out var view))
        {
            ApplyAlarmToCardView(view, BuildPreviewAlarmItem(real), AppServices.Current.Coordinator.Settings.Use24HourFormat);
        }
    }

    private void ClearAlarmPreview()
    {
        var previewId = _previewAlarmId;
        _previewAlarmId = null;
        _previewRepeatDays = null;
        _previewAlarmName = null;

        if (!previewId.HasValue)
        {
            return;
        }

        var real = AppServices.Current.Alarms.GetById(previewId.Value);
        if (real is not null && _cardViews.TryGetValue(previewId.Value, out var view))
        {
            ApplyAlarmToCardView(view, real, AppServices.Current.Coordinator.Settings.Use24HourFormat);
        }
    }

    private void RebuildCards()
    {
        var services = AppServices.Current;
        var items = services.Alarms.Items;
        var use24Hour = services.Coordinator.Settings.Use24HourFormat;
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
        _ringingAlarmIds.RemoveWhere(id => !activeIds.Contains(id));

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
        var shouldAnimateNew = _initialRenderDone;
        foreach (var item in items)
        {
            _orderedCardIds.Add(item.Id);
            var isNew = false;
            if (!_cardViews.TryGetValue(item.Id, out var view))
            {
                view = CreateAlarmCardView(item);
                _cardViews[item.Id] = view;
                CardsGrid.Children.Add(view.RootBorder);
                isNew = true;
            }

            var displayItem = _previewAlarmId == item.Id ? BuildPreviewAlarmItem(item) : item;
            ApplyAlarmToCardView(view, displayItem, use24Hour);
            if (isNew && shouldAnimateNew)
            {
                PlayEntranceAnimation(view.RootBorder);
            }
        }

        _initialRenderDone = true;
        LayoutCardsGrid(force: true);
    }

    private AlarmCardView CreateAlarmCardView(AlarmItem item)
    {
        var view = new AlarmCardView(item.Id);

        var rootBorder = new Border
        {
            Style = GetStyle("AlarmCardNormalStyle"),
            MinHeight = 166,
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
            if (IsDescendantOfInteractiveControl(e.OriginalSource as DependencyObject, rootBorder))
            {
                return;
            }

            await ShowAlarmDialogAsync(AppServices.Current.Alarms.GetById(view.AlarmId));
        };

        var cardStack = new StackPanel { Spacing = 2 };

        // Row 1: Large 58px Time + AM/PM on RIGHT (Win11 Clock) + ToggleSwitch
        var topRow = new Grid { ColumnSpacing = 8 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var timeStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(160) },
        };

        var timeDigitsText = new TextBlock
        {
            Style = GetStyle("AlarmTimeEnabledStyle"),
            Margin = new Thickness(0, -10, 0, -4),
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        Typography.SetNumeralStyle(timeDigitsText, FontNumeralStyle.Lining);

        var meridiemText = new TextBlock
        {
            Style = GetStyle("AlarmMeridiemEnabledStyle"),
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 8),
        };

        timeStack.Children.Add(timeDigitsText);
        timeStack.Children.Add(meridiemText);
        Grid.SetColumn(timeStack, 0);
        topRow.Children.Add(timeStack);

        var rightControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0),
        };

        var editBtn = CreateCardIconButton("\uE70F", "알람 편집", "AlarmCardIconButtonStyle");
        editBtn.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) };
        editBtn.Visibility = Visibility.Collapsed;
        editBtn.Opacity = 0;
        editBtn.Click += async (_, _) => await ShowAlarmDialogAsync(AppServices.Current.Alarms.GetById(view.AlarmId));

        var deleteBtn = CreateCardIconButton("\uE74D", "알람 삭제", "AlarmCardDangerIconButtonStyle");
        deleteBtn.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) };
        deleteBtn.Visibility = Visibility.Collapsed;
        deleteBtn.Opacity = 0;
        deleteBtn.Click += (_, _) => DeleteAlarmById(view.AlarmId);

        var enabledSwitch = new ToggleSwitch
        {
            OnContent = string.Empty,
            OffContent = string.Empty,
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) },
        };
        ToolTipService.SetToolTip(enabledSwitch, "알람 켜기 / 끄기");
        AutomationProperties.SetName(enabledSwitch, "알람 켜기 / 끄기");
        enabledSwitch.Toggled += (_, _) =>
        {
            if (view.SuppressToggle)
            {
                return;
            }

            var isOn = enabledSwitch.IsOn;
            if (!isOn && _ringingAlarmIds.Remove(view.AlarmId))
            {
                AppServices.Current.Audio.Stop();
            }

            AppServices.Current.Alarms.SetEnabled(view.AlarmId, isOn);
        };

        rightControls.Children.Add(editBtn);
        rightControls.Children.Add(deleteBtn);
        rightControls.Children.Add(enabledSwitch);
        Grid.SetColumn(rightControls, 1);
        topRow.Children.Add(rightControls);

        // Row 2: Bell + next trigger countdown (clean, no sound clutter on card face)
        var metaRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var bellIcon = new FontIcon
        {
            Style = GetStyle("AlarmMetaIconStyle"),
            Glyph = "\uEA8F",
            VerticalAlignment = VerticalAlignment.Center,
        };

        var etaText = new TextBlock
        {
            Style = GetStyle("AlarmMetaTextStyle"),
            VerticalAlignment = VerticalAlignment.Center,
        };

        metaRow.Children.Add(bellIcon);
        metaRow.Children.Add(etaText);

        // Row 3: Alarm Label
        var nameText = new TextBlock
        {
            Style = GetStyle("AlarmNameEnabledStyle"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 2),
        };

        // Row 4: Clean borderless Korean day letters (일 월 화 수 목 금 토)
        var daysPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 14,
            Margin = new Thickness(2, 4, 0, 2),
            VerticalAlignment = VerticalAlignment.Center,
        };

        foreach (var day in WeekDaysOrder)
        {
            var slot = new StackPanel
            {
                MinWidth = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            var label = new TextBlock
            {
                Text = TimeFormatter.DayOfWeekShortKo(day),
                Style = GetStyle("AlarmDayInactiveTextStyle"),
            };
            var bar = new Border
            {
                Style = GetStyle("AlarmDayActiveBarStyle"),
                Visibility = Visibility.Collapsed,
            };
            slot.Children.Add(label);
            slot.Children.Add(bar);
            daysPanel.Children.Add(slot);
            view.DaySlots[day] = (label, bar);
        }

        var bodyDetailsStack = new StackPanel
        {
            Spacing = 2,
            Margin = new Thickness(0, -2, 0, 0),
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(160) },
        };
        bodyDetailsStack.Children.Add(metaRow);
        bodyDetailsStack.Children.Add(nameText);
        bodyDetailsStack.Children.Add(daysPanel);

        // Ringing overlay strip
        var ringingStrip = new StackPanel
        {
            Spacing = 8,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 4, 0, 0),
        };
        ringingStrip.Children.Add(new Border { Style = GetStyle("AlarmDividerStyle") });

        var ringingContent = new Grid { ColumnSpacing = 8 };
        ringingContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ringingContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var ringingBadge = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var ringingIcon = new FontIcon
        {
            Style = GetStyle("AlarmRingingIconStyle"),
            Glyph = "\uEA8F",
            VerticalAlignment = VerticalAlignment.Center,
        };
        var ringingLabel = new TextBlock
        {
            Text = "알람 울림",
            Style = GetStyle("AlarmRingingBadgeTextStyle"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ringingBadge.Children.Add(ringingIcon);
        ringingBadge.Children.Add(ringingLabel);
        Grid.SetColumn(ringingBadge, 0);
        ringingContent.Children.Add(ringingBadge);

        var ringingButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var snoozeBtn = new Button
        {
            Content = "다시 알림",
            Style = GetStyle("AlarmPillButtonStyle"),
        };
        AutomationProperties.SetName(snoozeBtn, "다시 알림");
        snoozeBtn.Click += (_, _) => OnSnoozeAlarmClicked(view.AlarmId);

        var dismissBtn = new Button
        {
            Content = "끄기",
            Style = GetStyle("AlarmDismissPillButtonStyle"),
        };
        AutomationProperties.SetName(dismissBtn, "알람 끄기");
        dismissBtn.Click += (_, _) => OnDismissAlarmClicked(view.AlarmId);

        ringingButtons.Children.Add(snoozeBtn);
        ringingButtons.Children.Add(dismissBtn);
        Grid.SetColumn(ringingButtons, 1);
        ringingContent.Children.Add(ringingButtons);
        ringingStrip.Children.Add(ringingContent);

        cardStack.Children.Add(topRow);
        cardStack.Children.Add(bodyDetailsStack);
        cardStack.Children.Add(ringingStrip);
        rootBorder.Child = cardStack;

        view.RootBorder = rootBorder;
        view.TimeStack = timeStack;
        view.TimeDigitsText = timeDigitsText;
        view.MeridiemText = meridiemText;
        view.EnabledSwitch = enabledSwitch;
        view.BodyDetailsStack = bodyDetailsStack;
        view.NameText = nameText;
        view.EditButton = editBtn;
        view.DeleteButton = deleteBtn;
        view.EtaText = etaText;
        view.RingingStrip = ringingStrip;
        view.RingingBadge = ringingBadge;
        return view;
    }

    private void ApplyAlarmToCardView(AlarmCardView view, AlarmItem item, bool use24Hour)
    {
        var isRinging = _ringingAlarmIds.Contains(item.Id);
        var isLit = item.IsEnabled || isRinging;
        view.IsRinging = isRinging;

        if (use24Hour)
        {
            view.MeridiemText.Visibility = Visibility.Collapsed;
            view.TimeDigitsText.Text = $"{Math.Clamp(item.Hour24, 0, 23):00}:{Math.Clamp(item.Minute, 0, 59):00}";
        }
        else
        {
            var isPm = item.Hour24 >= 12;
            var hour12 = item.Hour24 % 12;
            if (hour12 == 0)
            {
                hour12 = 12;
            }

            view.MeridiemText.Text = isPm ? "오후" : "오전";
            view.MeridiemText.Visibility = Visibility.Visible;
            view.TimeDigitsText.Text = $"{hour12}:{Math.Clamp(item.Minute, 0, 59):00}";
        }

        view.TimeDigitsText.Style = GetStyle(isLit ? "AlarmTimeEnabledStyle" : "AlarmTimeDisabledStyle");
        view.MeridiemText.Style = GetStyle(isLit ? "AlarmMeridiemEnabledStyle" : "AlarmMeridiemDisabledStyle");
        view.NameText.Style = GetStyle(isLit ? "AlarmNameEnabledStyle" : "AlarmNameDisabledStyle");

        view.SuppressToggle = true;
        try
        {
            view.EnabledSwitch.IsOn = item.IsEnabled;
        }
        finally
        {
            view.SuppressToggle = false;
        }

        view.NameText.Text = item.Name;
        ApplyEditModeToCard(view);
        view.EtaText.Text = isRinging
            ? "지금 울리는 중"
            : AppServices.Current.Alarms.FormatTimeUntilTriggerKo(item);
        view.TimeStack.Opacity = isLit ? 1.0 : 0.72;
        view.BodyDetailsStack.Opacity = isLit ? 1.0 : 0.72;

        foreach (var day in WeekDaysOrder)
        {
            var isActive = item.HasDay(day) && isLit;
            var (label, bar) = view.DaySlots[day];
            label.Style = GetStyle(isActive ? "AlarmDayActiveTextStyle" : "AlarmDayInactiveTextStyle");
            bar.Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;
        }

        view.RingingStrip.Visibility = isRinging ? Visibility.Visible : Visibility.Collapsed;
        UpdateCardBorderStyle(view);

        if (isRinging)
        {
            view.StartPulse();
        }
        else
        {
            view.StopPulse();
        }
    }

    private void ApplyEditModeToCard(AlarmCardView view)
    {
        if (_isEditMode)
        {
            view.EditButton.Visibility = Visibility.Visible;
            view.DeleteButton.Visibility = Visibility.Visible;
            view.EditButton.Opacity = 1;
            view.DeleteButton.Opacity = 1;
            view.EnabledSwitch.Opacity = 0;
            view.EnabledSwitch.Visibility = Visibility.Collapsed;
        }
        else
        {
            view.EnabledSwitch.Visibility = Visibility.Visible;
            view.EnabledSwitch.Opacity = 1;
            view.EditButton.Opacity = 0;
            view.DeleteButton.Opacity = 0;
            view.EditButton.Visibility = Visibility.Collapsed;
            view.DeleteButton.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateCardBorderStyle(AlarmCardView view)
    {
        if (view.IsRinging)
        {
            view.RootBorder.Style = GetStyle("AlarmCardRingingStyle");
        }
        else if (view.IsHovered)
        {
            view.RootBorder.Style = GetStyle("AlarmCardHoverStyle");
        }
        else
        {
            view.RootBorder.Style = GetStyle("AlarmCardNormalStyle");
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

    private void OnSnoozeAlarmClicked(Guid id)
    {
        _ringingAlarmIds.Remove(id);
        AppServices.Current.Audio.Stop();
        AppServices.Current.Alarms.Snooze(id);
    }

    private void OnDismissAlarmClicked(Guid id)
    {
        _ringingAlarmIds.Remove(id);
        AppServices.Current.Audio.Stop();
        AppServices.Current.Alarms.Dismiss(id);
    }

    private void DeleteAlarmById(Guid id)
    {
        if (_ringingAlarmIds.Remove(id))
        {
            AppServices.Current.Audio.Stop();
        }

        AppServices.Current.Alarms.DeleteAlarm(id);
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
        var label = _isEditMode ? "편집 완료" : "알람 편집";
        ToolTipService.SetToolTip(EditModeToggle, label);
        AutomationProperties.SetName(EditModeToggle, label);
    }

    private async void OnAddAlarmClick(object sender, RoutedEventArgs e)
    {
        await ShowAlarmDialogAsync(existing: null);
    }

    private async Task ShowAlarmDialogAsync(AlarmItem? existing)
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
            var settings = services.Coordinator.Settings;
            var isEdit = existing is not null;

            // Synchronous picker setup BEFORE ShowAsync (zero Loaded race).
            var defaultLocal = DateTime.Now.AddMinutes(5);
            var initialHour24 = existing?.Hour24 ?? defaultLocal.Hour;
            var initialMinute = existing?.Minute ?? defaultLocal.Minute;

            var timePicker = new TimePickerControl();
            timePicker.Use24HourFormat = settings.Use24HourFormat;
            timePicker.SetTime(initialHour24, initialMinute, settings.Use24HourFormat);

            // Header row: title + optional trash button when editing
            var headerGrid = new Grid { Margin = new Thickness(0, -4, 0, 2) };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleText = new TextBlock
            {
                Text = isEdit ? "알람 편집" : "새 알람 추가",
                Style = (Style)Application.Current.Resources["ClockCardTitleStyle"],
                FontSize = 18,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(titleText, 0);
            headerGrid.Children.Add(titleText);

            var dialog = new ContentDialog
            {
                Style = GetStyle("AlarmDialogSurfaceStyle"),
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
            };

            if (isEdit)
            {
                var trashBtn = CreateCardIconButton("\uE74D", "알람 삭제", "AlarmCardDangerIconButtonStyle");
                trashBtn.Click += (_, _) =>
                {
                    DeleteAlarmById(existing!.Id);
                    dialog.Hide();
                };
                Grid.SetColumn(trashBtn, 1);
                headerGrid.Children.Add(trashBtn);
            }

            // Inline icon + TextBox
            var nameBox = new TextBox
            {
                PlaceholderText = $"알람({services.Alarms.Items.Count + 1})",
                Text = existing?.Name ?? string.Empty,
                MaxLength = 60,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetName(nameBox, "알람 이름");
            var nameRow = CreateInlineFieldRow("\uE70F", nameBox);

            // Repeat checkbox + 7 outlined circular day toggles (Win11 Clock parity)
            var selectedDays = new HashSet<DayOfWeek>(existing?.RepeatDays ?? Enumerable.Empty<DayOfWeek>());
            var suppressRepeatCheck = false;
            var repeatCheck = new CheckBox
            {
                Content = "알람 반복",
                IsChecked = selectedDays.Count > 0,
            };
            AutomationProperties.SetName(repeatCheck, "알람 반복");

            var dayButtonsPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Spacing = 8,
            };
            var dayToggles = new List<(DayOfWeek Day, ToggleButton Toggle)>();

            repeatCheck.Checked += (_, _) =>
            {
                if (suppressRepeatCheck || selectedDays.Count > 0)
                {
                    return;
                }

                // Default to weekdays when enabling repeat without any day chosen yet.
                foreach (var wd in new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday })
                {
                    selectedDays.Add(wd);
                }

                foreach (var (d, t) in dayToggles)
                {
                    t.IsChecked = selectedDays.Contains(d);
                }
            };

            repeatCheck.Unchecked += (_, _) =>
            {
                if (suppressRepeatCheck)
                {
                    return;
                }

                selectedDays.Clear();
                foreach (var (_, t) in dayToggles)
                {
                    t.IsChecked = false;
                }
            };

            foreach (var day in WeekDaysOrder)
            {
                var capturedDay = day;
                var toggle = new ToggleButton
                {
                    Content = TimeFormatter.DayOfWeekShortKo(day),
                    Style = GetStyle("AlarmDayPillToggleStyle"),
                    IsChecked = selectedDays.Contains(day),
                };
                AutomationProperties.SetName(toggle, $"{TimeFormatter.DayOfWeekShortKo(day)}요일 반복");
                toggle.Click += (_, _) =>
                {
                    if (toggle.IsChecked == true)
                    {
                        selectedDays.Add(capturedDay);
                    }
                    else
                    {
                        selectedDays.Remove(capturedDay);
                    }

                    suppressRepeatCheck = true;
                    try
                    {
                        repeatCheck.IsChecked = selectedDays.Count > 0;
                    }
                    finally
                    {
                        suppressRepeatCheck = false;
                    }
                };
                dayToggles.Add((day, toggle));
                dayButtonsPanel.Children.Add(toggle);
            }

            var repeatSection = new StackPanel
            {
                Spacing = 10,
                Children = { repeatCheck, dayButtonsPanel },
            };

            void PushLiveAlarmPreview()
            {
                if (isEdit && !saved)
                {
                    var (h24, min) = timePicker.GetCurrentTime();
                    ApplyAlarmPreview(existing!.Id, h24, min, selectedDays, nameBox.Text);
                }
            }

            timePicker.TimeChanged += (_, t) =>
            {
                if (isEdit && !saved)
                {
                    ApplyAlarmPreview(existing!.Id, t.Hour24, t.Minute, selectedDays, nameBox.Text);
                }
            };
            nameBox.TextChanged += (_, _) => PushLiveAlarmPreview();
            repeatCheck.Checked += (_, _) => PushLiveAlarmPreview();
            repeatCheck.Unchecked += (_, _) => PushLiveAlarmPreview();
            foreach (var (_, t) in dayToggles)
            {
                t.Click += (_, _) => PushLiveAlarmPreview();
            }

            // Inline icon + Sound ComboBox + Preview button
            var soundCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetName(soundCombo, "알림음");
            var selectedSoundId = SoundCatalog.NormalizeId(
                existing?.SoundId ?? settings.DefaultAlarmSoundId,
                SoundCatalog.DefaultAlarmSoundId);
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
                Style = GetStyle("AlarmSecondaryCircleButtonStyle"),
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

            // Inline icon + Snooze ComboBox (5/10/15/20/30분)
            var snoozeCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetName(snoozeCombo, "다시 알림 간격");
            var targetSnooze = existing?.SnoozeMinutes ?? settings.DefaultSnoozeMinutes;
            var snoozeValues = SnoozeOptionsMinutes.ToList();
            if (!snoozeValues.Contains(targetSnooze) && targetSnooze > 0)
            {
                snoozeValues.Add(targetSnooze);
                snoozeValues.Sort();
            }

            foreach (var minutes in snoozeValues)
            {
                var item = new ComboBoxItem
                {
                    Content = $"{minutes}분",
                    Tag = minutes,
                };
                snoozeCombo.Items.Add(item);
                if (minutes == targetSnooze)
                {
                    snoozeCombo.SelectedItem = item;
                }
            }

            if (snoozeCombo.SelectedItem is null && snoozeCombo.Items.Count > 0)
            {
                snoozeCombo.SelectedIndex = Math.Min(1, snoozeCombo.Items.Count - 1);
            }

            var snoozeRow = CreateInlineFieldRow("\uEA8F", snoozeCombo);

            // Compact Win11 footer buttons (140×33, r=4, 8px gap, left glyphs)
            var saveBtn = new Button
            {
                Style = GetStyle("AlarmDialogSaveButtonStyle"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = CreateButtonIconLabel("\uE74E", "저장"),
            };
            AutomationProperties.SetName(saveBtn, "저장");

            var cancelBtn = new Button
            {
                Style = GetStyle("AlarmDialogCancelButtonStyle"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = CreateButtonIconLabel("\uE711", "취소"),
            };
            AutomationProperties.SetName(cancelBtn, "취소");

            // Balanced for taller 154px single-row dial (74px middle band).
            var footerGrid = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 18, 0, 0) };
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(saveBtn, 0);
            Grid.SetColumn(cancelBtn, 1);
            footerGrid.Children.Add(saveBtn);
            footerGrid.Children.Add(cancelBtn);

            var contentStack = new StackPanel
            {
                Spacing = 15,
                Width = 290,
                Children =
                {
                    headerGrid,
                    timePicker,
                    nameRow,
                    repeatSection,
                    soundRow,
                    snoozeRow,
                    footerGrid,
                },
            };

            dialog.Content = contentStack;

            bool TrySave()
            {
                // Always read live displayed picker values directly — zero Loaded-race caching.
                var (hour24, minute) = timePicker.GetCurrentTime();
                var soundId = GetSelectedSoundId(soundCombo);
                var snoozeMinutes = GetSelectedSnoozeMinutes(snoozeCombo, settings.DefaultSnoozeMinutes);
                var rawName = nameBox.Text?.Trim();
                var finalName = string.IsNullOrEmpty(rawName) ? "알람" : rawName;
                var orderedDays = WeekDaysOrder.Where(selectedDays.Contains).ToList();

                if (isEdit)
                {
                    _previewAlarmId = null;
                    _previewRepeatDays = null;
                    _previewAlarmName = null;
                    if (_ringingAlarmIds.Remove(existing!.Id))
                    {
                        services.Audio.Stop();
                    }

                    services.Alarms.UpdateAlarm(
                        existing.Id,
                        finalName,
                        hour24,
                        minute,
                        orderedDays,
                        soundId,
                        snoozeMinutes,
                        isEnabled: true);
                }
                else
                {
                    services.Alarms.AddAlarm(
                        finalName,
                        hour24,
                        minute,
                        orderedDays,
                        soundId,
                        snoozeMinutes,
                        isEnabled: true);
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

                ClearAlarmPreview();
            };

            await dialog.ShowAsync();
        }
        finally
        {
            ClearAlarmPreview();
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
            Style = GetStyle("AlarmDialogInlineIconStyle"),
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

        return SoundCatalog.DefaultAlarmSoundId;
    }

    private static int GetSelectedSnoozeMinutes(ComboBox combo, int fallback)
    {
        if (combo.SelectedItem is ComboBoxItem item && item.Tag is int minutes && minutes > 0)
        {
            return minutes;
        }

        return Math.Clamp(fallback, 1, 120);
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

    private static bool IsDescendantOfInteractiveControl(DependencyObject? element, DependencyObject boundary)
    {
        var current = element;
        while (current is not null && !ReferenceEquals(current, boundary))
        {
            if (current is Button or ToggleSwitch)
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private sealed class AlarmCardView
    {
        private Storyboard? _pulseStoryboard;

        public Guid AlarmId { get; }
        public bool IsRinging { get; set; }
        public bool IsHovered { get; set; }
        public bool SuppressToggle { get; set; }

        public Border RootBorder { get; set; } = null!;
        public StackPanel TimeStack { get; set; } = null!;
        public TextBlock TimeDigitsText { get; set; } = null!;
        public TextBlock MeridiemText { get; set; } = null!;
        public ToggleSwitch EnabledSwitch { get; set; } = null!;
        public StackPanel BodyDetailsStack { get; set; } = null!;
        public TextBlock NameText { get; set; } = null!;
        public Button EditButton { get; set; } = null!;
        public Button DeleteButton { get; set; } = null!;
        public TextBlock EtaText { get; set; } = null!;
        public Dictionary<DayOfWeek, (TextBlock Label, Border Bar)> DaySlots { get; } = new();
        public StackPanel RingingStrip { get; set; } = null!;
        public StackPanel RingingBadge { get; set; } = null!;

        public AlarmCardView(Guid alarmId)
        {
            AlarmId = alarmId;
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
                To = 0.42,
                Duration = new Duration(TimeSpan.FromMilliseconds(600)),
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            };
            Storyboard.SetTarget(anim, RingingBadge);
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
                RingingBadge.Opacity = 1.0;
            }
        }
    }
}
