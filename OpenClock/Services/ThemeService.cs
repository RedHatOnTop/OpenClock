using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using OpenClock.Core.Models;
using OpenClock.Core.Services;
using Windows.UI;

namespace OpenClock.Services;

public sealed class ThemeService
{
    private readonly AppStateCoordinator _coordinator;
    private FrameworkElement? _rootElement;
    private AppWindow? _appWindow;

    public event EventHandler<AppThemePreference>? ThemeChanged;

    public ThemeService(AppStateCoordinator coordinator)
    {
        _coordinator = coordinator;
    }

    public AppThemePreference CurrentPreference => _coordinator.Settings.Theme;

    public void Attach(FrameworkElement rootElement, AppWindow appWindow)
    {
        _rootElement = rootElement;
        _appWindow = appWindow;
        _rootElement.ActualThemeChanged += OnActualThemeChanged;
        ApplyTheme(_coordinator.Settings.Theme, persist: false);
    }

    public void ApplyTheme(AppThemePreference preference, bool persist = true)
    {
        if (persist)
        {
            _coordinator.UpdateSettings(s => s.Theme = preference);
        }

        if (_rootElement is not null)
        {
            _rootElement.RequestedTheme = preference switch
            {
                AppThemePreference.Dark => ElementTheme.Dark,
                AppThemePreference.Light => ElementTheme.Light,
                _ => ElementTheme.Default,
            };
        }

        UpdateTitleBarColors();
        ThemeChanged?.Invoke(this, preference);
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args) => UpdateTitleBarColors();

    public void UpdateTitleBarColors()
    {
        if (_appWindow is null || !AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        var titleBar = _appWindow.TitleBar;
        var isDark = _rootElement?.ActualTheme == ElementTheme.Dark;

        titleBar.BackgroundColor = Colors.Transparent;
        titleBar.InactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        if (isDark)
        {
            titleBar.ForegroundColor = Colors.White;
            titleBar.InactiveForegroundColor = Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF);
            titleBar.ButtonForegroundColor = Colors.White;
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF);
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF);
            titleBar.ButtonHoverForegroundColor = Colors.White;
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF);
            titleBar.ButtonPressedForegroundColor = Colors.White;
        }
        else
        {
            titleBar.ForegroundColor = Color.FromArgb(0xFF, 0x1A, 0x1A, 0x1A);
            titleBar.InactiveForegroundColor = Color.FromArgb(0x99, 0x1A, 0x1A, 0x1A);
            titleBar.ButtonForegroundColor = Color.FromArgb(0xFF, 0x1A, 0x1A, 0x1A);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(0x80, 0x1A, 0x1A, 0x1A);
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(0x14, 0x00, 0x00, 0x00);
            titleBar.ButtonHoverForegroundColor = Color.FromArgb(0xFF, 0x00, 0x00, 0x00);
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(0x26, 0x00, 0x00, 0x00);
            titleBar.ButtonPressedForegroundColor = Color.FromArgb(0xFF, 0x00, 0x00, 0x00);
        }
    }
}
