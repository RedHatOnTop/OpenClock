using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using OpenClock.Pages;
using OpenClock.Services;

namespace OpenClock;

public sealed partial class MainWindow : Window
{
    private static readonly string[] NavOrder = { "focus", "timers", "alarms", "stopwatch", "worldclock", "settings" };

    private NotificationBannerRequest? _activeBanner;
    private bool _suppressNavSelection;
    private bool _didInitialFocusClear;
    private string? _currentNavTag;

    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        var services = App.Services;
        services.Window.Attach(this);
        if (services.Window.AppWindow is not null)
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "OpenClock.ico");
            if (File.Exists(iconPath))
            {
                services.Window.AppWindow.SetIcon(iconPath);
            }

            services.Theme.Attach(RootGrid, services.Window.AppWindow);
        }

        services.Notifications.InAppBannerRequested += OnInAppBannerRequested;
        services.Window.CompactOverlayChanged += OnCompactOverlayChanged;
        Activated += OnWindowActivated;
        SizeChanged += OnWindowSizeChanged;
        Closed += OnWindowClosed;

        UpdatePaneToggleVisibility(Bounds.Width);

        var initialTag = services.Coordinator.Settings.SelectedNavTag;
        if (string.IsNullOrWhiteSpace(initialTag) || ResolvePageType(initialTag) is null)
        {
            initialTag = "focus";
        }

        NavigateToTag(initialTag, persist: false);
    }

    public void NavigateToTag(string tag, bool persist = true)
    {
        var pageType = ResolvePageType(tag);
        if (pageType is null)
        {
            return;
        }

        _suppressNavSelection = true;
        try
        {
            var match = NavView.MenuItems
                .Concat(NavView.FooterMenuItems)
                .OfType<NavigationViewItem>()
                .FirstOrDefault(item => string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase));

            if (match is not null)
            {
                NavView.SelectedItem = match;
            }
        }
        finally
        {
            _suppressNavSelection = false;
        }

        if (ContentFrame.CurrentSourcePageType != pageType)
        {
            NavigationTransitionInfo transition;
            if (_currentNavTag is null)
            {
                transition = new SuppressNavigationTransitionInfo();
            }
            else
            {
                var oldIdx = Array.FindIndex(NavOrder, t => string.Equals(t, _currentNavTag, StringComparison.OrdinalIgnoreCase));
                var newIdx = Array.FindIndex(NavOrder, t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase));
                transition = newIdx >= oldIdx
                    ? new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromBottom }
                    : new EntranceNavigationTransitionInfo();
            }

            ContentFrame.Navigate(pageType, null, transition);
            _currentNavTag = tag;
        }

        if (persist)
        {
            App.Services.Coordinator.UpdateSettings(s => s.SelectedNavTag = tag);
            // Clear lingering white keyboard focus box on nav item after click/UIA navigation.
            DispatcherQueue.TryEnqueue(() => ContentFrame.Focus(FocusState.Pointer));
        }
    }

    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_suppressNavSelection)
        {
            return;
        }

        if (args.SelectedItemContainer is NavigationViewItem item && item.Tag is string tag)
        {
            NavigateToTag(tag, persist: true);
        }
    }

    private void OnInAppBannerRequested(object? sender, NotificationBannerRequest request)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _activeBanner = request;
            NotificationBanner.Title = request.Title;
            NotificationBanner.Message = request.Message;
            NotificationBanner.Severity = request.Kind switch
            {
                "alarm" => InfoBarSeverity.Warning,
                "timer" => InfoBarSeverity.Success,
                _ => InfoBarSeverity.Informational,
            };

            if (!string.IsNullOrEmpty(request.PrimaryActionLabel))
            {
                BannerPrimaryButton.Content = request.PrimaryActionLabel;
                BannerPrimaryButton.Visibility = Visibility.Visible;
            }
            else
            {
                BannerPrimaryButton.Visibility = Visibility.Collapsed;
            }

            if (!string.IsNullOrEmpty(request.SecondaryActionLabel))
            {
                BannerSecondaryButton.Content = request.SecondaryActionLabel;
                BannerSecondaryButton.Visibility = Visibility.Visible;
            }
            else
            {
                BannerSecondaryButton.Visibility = Visibility.Collapsed;
            }

            NotificationBanner.IsOpen = true;
        });
    }

    private void OnBannerPrimaryClick(object sender, RoutedEventArgs e)
    {
        var banner = _activeBanner;
        NotificationBanner.IsOpen = false;
        if (banner is not null && !string.IsNullOrEmpty(banner.PrimaryActionId))
        {
            App.Services.Notifications.InvokeBannerAction(banner.Kind, banner.ItemId, banner.PrimaryActionId);
        }
    }

    private void OnBannerSecondaryClick(object sender, RoutedEventArgs e)
    {
        var banner = _activeBanner;
        NotificationBanner.IsOpen = false;
        if (banner is not null && !string.IsNullOrEmpty(banner.SecondaryActionId))
        {
            App.Services.Notifications.InvokeBannerAction(banner.Kind, banner.ItemId, banner.SecondaryActionId);
        }
    }

    private void OnBannerClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton)
        {
            App.Services.Audio.Stop();
        }
    }

    private void OnCompactOverlayChanged(object? sender, bool isCompact)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            AppTitleBar.Visibility = isCompact ? Visibility.Collapsed : Visibility.Visible;
            CompactOverlayBar.Visibility = isCompact ? Visibility.Visible : Visibility.Collapsed;
            NavView.IsPaneVisible = !isCompact;
            NavView.Margin = isCompact ? new Thickness(0, 32, 0, 0) : new Thickness(0);
            UpdatePaneToggleVisibility(isCompact ? 0 : Bounds.Width);
            SetTitleBar(isCompact ? CompactOverlayBar : AppTitleBar);
            ContentFrame.Focus(FocusState.Pointer);
        });
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (!_didInitialFocusClear && args.WindowActivationState != WindowActivationState.Deactivated)
        {
            _didInitialFocusClear = true;
            DispatcherQueue.TryEnqueue(() => ContentFrame.Focus(FocusState.Pointer));
        }
    }

    private void OnWindowSizeChanged(object sender, WindowSizeChangedEventArgs args)
    {
        UpdatePaneToggleVisibility(App.Services.Window.IsCompactOverlay ? 0 : args.Size.Width);
    }

    private void UpdatePaneToggleVisibility(double width)
    {
        var isCompactOverlay = App.Services.Window.IsCompactOverlay;
        NavView.IsPaneToggleButtonVisible = !isCompactOverlay && width > 0 && width < 1008;
    }

    private void OnExitCompactOverlayClick(object sender, RoutedEventArgs e)
    {
        App.Services.Window.ExitCompactOverlay();
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        Activated -= OnWindowActivated;
        SizeChanged -= OnWindowSizeChanged;
        App.Services.Notifications.InAppBannerRequested -= OnInAppBannerRequested;
        App.Services.Window.CompactOverlayChanged -= OnCompactOverlayChanged;
    }

    private static Type? ResolvePageType(string tag) => tag.ToLowerInvariant() switch
    {
        "focus" => typeof(FocusPage),
        "timers" => typeof(TimersPage),
        "alarms" => typeof(AlarmsPage),
        "stopwatch" => typeof(StopwatchPage),
        "worldclock" => typeof(WorldClockPage),
        "settings" => typeof(SettingsPage),
        _ => null,
    };
}
