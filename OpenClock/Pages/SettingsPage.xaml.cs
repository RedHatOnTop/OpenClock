using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using OpenClock.Core.Formatting;
using OpenClock.Core.Models;
using OpenClock.Services;
using Windows.System;

namespace OpenClock.Pages;

public sealed partial class SettingsPage : Page
{
    private static double s_previewVolume = 0.85;

    private bool _isSubscribed;
    private bool _suppressUiEvents;
    private string? _activePreviewTarget;

    public SettingsPage()
    {
        InitializeComponent();
        InitSoundCombos();
        SizeChanged += OnPageSizeChanged;
        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
        ActualThemeChanged += OnPageActualThemeChanged;
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e) => UpdateContentWidth(e.NewSize.Width);

    private void UpdateContentWidth(double pageWidth)
    {
        if (pageWidth > 0)
        {
            var sidePad = pageWidth < 700 ? 20.0 : 56.0;
            ContentStackPanel.Padding = new Thickness(sidePad, 31, sidePad, 48);
            ContentStackPanel.Width = Math.Max(300, Math.Min(885 + (sidePad * 2), pageWidth));
        }
    }

    private void InitSoundCombos()
    {
        _suppressUiEvents = true;
        try
        {
            DefaultTimerSoundComboBox.Items.Clear();
            DefaultAlarmSoundComboBox.Items.Clear();
            foreach (var sound in SoundCatalog.All)
            {
                DefaultTimerSoundComboBox.Items.Add(new ComboBoxItem { Content = sound.DisplayNameKo, Tag = sound.Id });
                DefaultAlarmSoundComboBox.Items.Add(new ComboBoxItem { Content = sound.DisplayNameKo, Tag = sound.Id });
            }
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private static string? GetSelectedSoundId(ComboBox combo) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag as string;

    private static void SelectSoundItem(ComboBox combo, string soundId)
    {
        var normalized = SoundCatalog.GetById(soundId).Id;
        foreach (var obj in combo.Items)
        {
            if (obj is ComboBoxItem item &&
                string.Equals(item.Tag as string, normalized, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }

        if (combo.Items.Count > 0)
        {
            combo.SelectedIndex = 0;
        }
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        SubscribeEvents();
        UpdateContentWidth(ActualWidth);
        RefreshAllUI();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        UnsubscribeEvents();
        base.OnNavigatedFrom(e);
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        SubscribeEvents();
        UpdateContentWidth(ActualWidth);
        RefreshAllUI();
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e) => UnsubscribeEvents();

    private void SubscribeEvents()
    {
        if (_isSubscribed)
        {
            return;
        }

        var services = AppServices.Current;
        services.Coordinator.SettingsChanged += OnSettingsChanged;
        services.Focus.StateChanged += OnFocusStateChanged;
        services.Theme.ThemeChanged += OnThemeChanged;
        services.Audio.PlaybackStateChanged += OnAudioPlaybackStateChanged;
        _isSubscribed = true;
    }

    private void UnsubscribeEvents()
    {
        if (!_isSubscribed)
        {
            return;
        }

        var services = AppServices.Current;
        services.Coordinator.SettingsChanged -= OnSettingsChanged;
        services.Focus.StateChanged -= OnFocusStateChanged;
        services.Theme.ThemeChanged -= OnThemeChanged;
        services.Audio.PlaybackStateChanged -= OnAudioPlaybackStateChanged;
        _isSubscribed = false;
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

    private void OnSettingsChanged(object? sender, EventArgs e) => RunOnUi(RefreshAllUI);
    private void OnFocusStateChanged(object? sender, EventArgs e) => RunOnUi(RefreshAllUI);
    private void OnThemeChanged(object? sender, AppThemePreference e) => RunOnUi(RefreshAllUI);
    private void OnPageActualThemeChanged(FrameworkElement sender, object args) => UpdateToastStatusUI();

    private void OnAudioPlaybackStateChanged(object? sender, EventArgs e)
    {
        RunOnUi(() =>
        {
            if (!AppServices.Current.Audio.IsPlaying)
            {
                _activePreviewTarget = null;
            }

            UpdatePreviewButtonsUI();
        });
    }

    private void RefreshAllUI()
    {
        var services = AppServices.Current;
        var settings = services.Coordinator.Settings;
        var focus = services.Focus.State;

        _suppressUiEvents = true;
        try
        {
            var focusMin = Math.Clamp(focus.DefaultSessionMinutes, 15, 240);
            DefaultFocusDurationSlider.Value = focusMin;
            DefaultFocusDurationText.Text = $"{focusMin}분";
            SkipBreaksToggle.IsOn = focus.SkipBreaks;
            SkipBreaksStateText.Text = focus.SkipBreaks ? "켬" : "끔";

            ThemeComboBox.SelectedIndex = settings.Theme switch
            {
                AppThemePreference.Dark => 1,
                AppThemePreference.Light => 2,
                _ => 0,
            };

            Use24HourToggle.IsOn = settings.Use24HourFormat;
            Use24HourStateText.Text = settings.Use24HourFormat ? "켬" : "끔";

            SoundEnabledToggle.IsOn = settings.SoundEnabled;
            SoundEnabledStateText.Text = settings.SoundEnabled ? "켬" : "끔";

            NotificationsEnabledToggle.IsOn = settings.NotificationsEnabled;
            NotificationsEnabledStateText.Text = settings.NotificationsEnabled ? "켬" : "끔";

            SelectSoundItem(DefaultTimerSoundComboBox, settings.DefaultTimerSoundId);
            SelectSoundItem(DefaultAlarmSoundComboBox, settings.DefaultAlarmSoundId);

            var volPercent = (int)Math.Round(Math.Clamp(s_previewVolume, 0.0, 1.0) * 100.0);
            DefaultVolumeSlider.Value = volPercent;
            DefaultVolumeText.Text = $"{volPercent}%";
            VolumeRowIcon.Glyph = volPercent == 0 ? "\uE74F" : "\uE767";
        }
        finally
        {
            _suppressUiEvents = false;
        }

        StateFilePathText.Text = services.Coordinator.Persistence.FilePath;
        UpdateToastStatusUI();
        UpdatePreviewButtonsUI();
    }

    private void UpdateToastStatusUI()
    {
        var isRegistered = AppServices.Current.Notifications.IsToastRegistered;
        if (isRegistered)
        {
            var successBrush = ResolveThemeBrush("ClockSuccessBrush");
            ToastStatusDot.Fill = successBrush;
            ToastStatusLabel.Text = "Windows 알림 등록됨";
            ToastStatusLabel.Foreground = successBrush;
            ToastStatusBadge.BorderBrush = successBrush;
            ToastStatusDetailText.Text = $"AppUserModelID({NotificationService.AppUserModelId}) 등록됨 · 토스트 및 인앱 배너 활성";
        }
        else
        {
            var accentBrush = ResolveThemeBrush("ClockAccentBrush");
            ToastStatusDot.Fill = accentBrush;
            ToastStatusLabel.Text = "인앱 배너 모드";
            ToastStatusLabel.Foreground = accentBrush;
            ToastStatusBadge.BorderBrush = accentBrush;
            ToastStatusDetailText.Text = "토스트 미등록 상태 · 상단 인앱 배너로 대체 표시";
        }
    }

    private void UpdatePreviewButtonsUI()
    {
        var isPlaying = AppServices.Current.Audio.IsPlaying;
        var timerPlaying = isPlaying && _activePreviewTarget == "timer";
        var alarmPlaying = isPlaying && _activePreviewTarget == "alarm";

        TimerSoundPreviewIcon.Glyph = timerPlaying ? "\uE71A" : "\uE768";
        ToolTipService.SetToolTip(TimerSoundPreviewButton, timerPlaying ? "중지" : "미리 듣기");
        AutomationProperties.SetName(TimerSoundPreviewButton, timerPlaying ? "타이머 소리 중지" : "타이머 소리 미리 듣기");

        AlarmSoundPreviewIcon.Glyph = alarmPlaying ? "\uE71A" : "\uE768";
        ToolTipService.SetToolTip(AlarmSoundPreviewButton, alarmPlaying ? "중지" : "미리 듣기");
        AutomationProperties.SetName(AlarmSoundPreviewButton, alarmPlaying ? "알람 소리 중지" : "알람 소리 미리 듣기");
    }

    private Brush ResolveThemeBrush(string key)
    {
        var isLight = ActualTheme == ElementTheme.Light ||
                      (ActualTheme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Light);
        var themeKey = isLight ? "Light" : "Dark";
        foreach (var dict in Application.Current.Resources.MergedDictionaries)
        {
            if (dict.ThemeDictionaries.TryGetValue(themeKey, out var themedObj) &&
                themedObj is ResourceDictionary themeDict &&
                themeDict.TryGetValue(key, out var brushObj) &&
                brushObj is Brush brush)
            {
                return brush;
            }
        }

        return Application.Current.Resources.TryGetValue(key, out var fallbackObj) && fallbackObj is Brush fallback
            ? fallback
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    private void OnDefaultFocusDurationChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (DefaultFocusDurationText is null)
        {
            return;
        }

        var minutes = Math.Clamp((int)Math.Round(e.NewValue), 15, 240);
        DefaultFocusDurationText.Text = $"{minutes}분";
        if (!_suppressUiEvents)
        {
            AppServices.Current.Focus.SetDefaultSessionMinutes(minutes);
        }
    }

    private void OnSkipBreaksToggled(object sender, RoutedEventArgs e)
    {
        SkipBreaksStateText.Text = SkipBreaksToggle.IsOn ? "켬" : "끔";
        if (!_suppressUiEvents)
        {
            AppServices.Current.Focus.SetSkipBreaks(SkipBreaksToggle.IsOn);
        }
    }

    private void OnThemeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || ThemeComboBox.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        var preference = item.Tag?.ToString() switch
        {
            "Dark" => AppThemePreference.Dark,
            "Light" => AppThemePreference.Light,
            _ => AppThemePreference.System,
        };
        AppServices.Current.Theme.ApplyTheme(preference, persist: true);
    }

    private void OnUse24HourToggled(object sender, RoutedEventArgs e)
    {
        Use24HourStateText.Text = Use24HourToggle.IsOn ? "켬" : "끔";
        if (!_suppressUiEvents)
        {
            var enabled = Use24HourToggle.IsOn;
            AppServices.Current.Coordinator.UpdateSettings(s => s.Use24HourFormat = enabled);
        }
    }

    private void OnSoundEnabledToggled(object sender, RoutedEventArgs e)
    {
        SoundEnabledStateText.Text = SoundEnabledToggle.IsOn ? "켬" : "끔";
        if (!_suppressUiEvents)
        {
            var enabled = SoundEnabledToggle.IsOn;
            AppServices.Current.Coordinator.UpdateSettings(s => s.SoundEnabled = enabled);
        }
    }

    private void OnNotificationsEnabledToggled(object sender, RoutedEventArgs e)
    {
        NotificationsEnabledStateText.Text = NotificationsEnabledToggle.IsOn ? "켬" : "끔";
        if (!_suppressUiEvents)
        {
            var enabled = NotificationsEnabledToggle.IsOn;
            AppServices.Current.Coordinator.UpdateSettings(s => s.NotificationsEnabled = enabled);
        }
    }

    private void OnDefaultTimerSoundChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents)
        {
            return;
        }

        var soundId = GetSelectedSoundId(DefaultTimerSoundComboBox);
        if (!string.IsNullOrEmpty(soundId))
        {
            AppServices.Current.Coordinator.UpdateSettings(s => s.DefaultTimerSoundId = soundId);
        }
    }

    private void OnDefaultAlarmSoundChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents)
        {
            return;
        }

        var soundId = GetSelectedSoundId(DefaultAlarmSoundComboBox);
        if (!string.IsNullOrEmpty(soundId))
        {
            AppServices.Current.Coordinator.UpdateSettings(s => s.DefaultAlarmSoundId = soundId);
        }
    }

    private void OnDefaultVolumeChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (DefaultVolumeText is null || VolumeRowIcon is null)
        {
            return;
        }

        var volPercent = (int)Math.Round(e.NewValue);
        s_previewVolume = Math.Clamp(volPercent / 100.0, 0.0, 1.0);
        DefaultVolumeText.Text = $"{volPercent}%";
        VolumeRowIcon.Glyph = volPercent == 0 ? "\uE74F" : "\uE767";
    }

    private void OnTimerSoundPreviewClick(object sender, RoutedEventArgs e)
    {
        var audio = AppServices.Current.Audio;
        if (audio.IsPlaying && _activePreviewTarget == "timer")
        {
            audio.Stop();
            _activePreviewTarget = null;
            UpdatePreviewButtonsUI();
            return;
        }

        var soundId = GetSelectedSoundId(DefaultTimerSoundComboBox)
                      ?? AppServices.Current.Coordinator.Settings.DefaultTimerSoundId;
        _activePreviewTarget = "timer";
        audio.PlayPreview(soundId, volume: s_previewVolume);
        UpdatePreviewButtonsUI();
    }

    private void OnAlarmSoundPreviewClick(object sender, RoutedEventArgs e)
    {
        var audio = AppServices.Current.Audio;
        if (audio.IsPlaying && _activePreviewTarget == "alarm")
        {
            audio.Stop();
            _activePreviewTarget = null;
            UpdatePreviewButtonsUI();
            return;
        }

        var soundId = GetSelectedSoundId(DefaultAlarmSoundComboBox)
                      ?? AppServices.Current.Coordinator.Settings.DefaultAlarmSoundId;
        _activePreviewTarget = "alarm";
        audio.PlayPreview(soundId, volume: s_previewVolume);
        UpdatePreviewButtonsUI();
    }

    private void OnSendTestNotificationClick(object sender, RoutedEventArgs e)
    {
        var services = AppServices.Current;
        services.Notifications.RaiseTimerNotification(
            Guid.Empty,
            "테스트 알림",
            "OpenClock 알림이 정상적으로 표시되고 있습니다.",
            notificationsEnabled: true);

        TestNotificationFeedbackText.Visibility = Visibility.Visible;
        TestNotificationFeedbackText.Text = services.Notifications.IsToastRegistered
            ? "테스트 알림(인앱 배너 및 Windows 토스트)을 전송했습니다."
            : "테스트 인앱 배너를 표시했습니다. (현재 토스트 미등록 상태)";
    }

    private async void OnOpenWindowsNotificationSettingsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await Launcher.LaunchUriAsync(new Uri("ms-settings:notifications"));
        }
        catch (Exception ex)
        {
            AppServices.Current.Log.Warn($"Failed to open Windows notification settings: {ex.Message}");
            TestNotificationFeedbackText.Visibility = Visibility.Visible;
            TestNotificationFeedbackText.Text = "Windows 알림 설정 화면을 열지 못했습니다.";
        }
    }

    private void OnSaveNowClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var services = AppServices.Current;
            services.Coordinator.SaveNow();
            var now = services.Coordinator.Clock.LocalNow;
            var timeText = TimeFormatter.FormatClockTimeKo(now.Hour, now.Minute, services.Coordinator.Settings.Use24HourFormat);
            DataActionFeedbackText.Foreground = ResolveThemeBrush("ClockSuccessBrush");
            DataActionFeedbackText.Text = $"저장되었습니다 ({timeText}:{now.Second:00}).";
            DataActionFeedbackText.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            AppServices.Current.Log.Error("Manual SaveNow failed from SettingsPage.", ex);
            DataActionFeedbackText.Foreground = ResolveThemeBrush("ClockDangerBrush");
            DataActionFeedbackText.Text = $"저장에 실패했습니다: {ex.Message}";
            DataActionFeedbackText.Visibility = Visibility.Visible;
        }
    }

    private void OnOpenDataFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = Path.GetDirectoryName(AppServices.Current.Coordinator.Persistence.FilePath);
            if (string.IsNullOrWhiteSpace(dir))
            {
                return;
            }

            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{dir}\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            AppServices.Current.Log.Error("Failed to open data folder from SettingsPage.", ex);
            DataActionFeedbackText.Foreground = ResolveThemeBrush("ClockDangerBrush");
            DataActionFeedbackText.Text = $"데이터 폴더를 열지 못했습니다: {ex.Message}";
            DataActionFeedbackText.Visibility = Visibility.Visible;
        }
    }
}
