using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using OpenClock.Core.Models;
using OpenClock.Core.Services;
using Windows.Graphics;
using WinRT.Interop;

namespace OpenClock.Services;

public sealed class WindowService
{
    private readonly AppStateCoordinator _coordinator;
    private readonly LogService _log;
    private Window? _window;
    private AppWindow? _appWindow;
    private bool _isCompactOverlay;
    private WindowBounds? _normalBoundsBeforeOverlay;

    public event EventHandler<bool>? CompactOverlayChanged;

    public WindowService(AppStateCoordinator coordinator, LogService log)
    {
        _coordinator = coordinator;
        _log = log;
    }

    public bool IsCompactOverlay => _isCompactOverlay;

    public AppWindow? AppWindow => _appWindow;

    public void Attach(Window window)
    {
        _window = window;
        var hwnd = WindowNative.GetWindowHandle(window);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        _appWindow = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(windowId);

        RestoreMainBounds();
        _appWindow.Closing += OnWindowClosing;
    }

    public void EnterCompactOverlay(int? width = null, int? height = null)
    {
        if (_appWindow is null || _isCompactOverlay)
        {
            return;
        }

        try
        {
            _normalBoundsBeforeOverlay = CaptureCurrentBounds();
            _coordinator.UpdateSettings(s => s.MainWindowBounds = _normalBoundsBeforeOverlay.Clone());

            var overlay = _coordinator.Settings.CompactOverlayBounds;
            var targetW = Math.Clamp(width ?? overlay.Width, 260, 640);
            var targetH = Math.Clamp(height ?? overlay.Height, 150, 480);

            _appWindow.SetPresenter(AppWindowPresenterKind.CompactOverlay);
            _appWindow.Resize(new SizeInt32(targetW, targetH));
            if (overlay.HasPosition)
            {
                var safeRect = EnsureOnScreen(new RectInt32(overlay.X, overlay.Y, targetW, targetH));
                _appWindow.Move(new PointInt32(safeRect.X, safeRect.Y));
            }

            _isCompactOverlay = true;
            CompactOverlayChanged?.Invoke(this, true);
        }
        catch (Exception ex)
        {
            _log.Error("Failed to enter Compact Overlay mode.", ex);
        }
    }

    public void ExitCompactOverlay()
    {
        if (_appWindow is null || !_isCompactOverlay)
        {
            return;
        }

        try
        {
            var overlayBounds = CaptureCurrentBounds();
            _coordinator.UpdateSettings(s => s.CompactOverlayBounds = overlayBounds);

            _appWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
            var restore = _normalBoundsBeforeOverlay ?? _coordinator.Settings.MainWindowBounds;
            ApplyBounds(restore);

            _isCompactOverlay = false;
            CompactOverlayChanged?.Invoke(this, false);
        }
        catch (Exception ex)
        {
            _log.Error("Failed to exit Compact Overlay mode.", ex);
        }
    }

    public void ToggleCompactOverlay()
    {
        if (_isCompactOverlay)
        {
            ExitCompactOverlay();
        }
        else
        {
            EnterCompactOverlay();
        }
    }

    public void SaveBoundsNow()
    {
        if (_appWindow is null)
        {
            return;
        }

        var bounds = CaptureCurrentBounds();
        if (_isCompactOverlay)
        {
            _coordinator.UpdateSettings(s => s.CompactOverlayBounds = bounds);
        }
        else
        {
            _coordinator.UpdateSettings(s => s.MainWindowBounds = bounds);
        }
    }

    private void OnWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        try
        {
            SaveBoundsNow();
            _coordinator.SaveNow();
        }
        catch (Exception ex)
        {
            _log.Error("Error persisting state on close.", ex);
        }
    }

    private void RestoreMainBounds()
    {
        if (_appWindow is null)
        {
            return;
        }

        try
        {
            ApplyBounds(_coordinator.Settings.MainWindowBounds);
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not restore window bounds: {ex.Message}");
        }
    }

    private void ApplyBounds(WindowBounds bounds)
    {
        if (_appWindow is null)
        {
            return;
        }

        var w = Math.Clamp(bounds.Width <= 0 ? 1120 : bounds.Width, 640, 3840);
        var h = Math.Clamp(bounds.Height <= 0 ? 740 : bounds.Height, 480, 2160);

        if (bounds.HasPosition)
        {
            var safe = EnsureOnScreen(new RectInt32(bounds.X, bounds.Y, w, h));
            _appWindow.MoveAndResize(safe);
        }
        else
        {
            _appWindow.Resize(new SizeInt32(w, h));
        }

        if (bounds.IsMaximized && _appWindow.Presenter is OverlappedPresenter overlapped)
        {
            overlapped.Maximize();
        }
    }

    private WindowBounds CaptureCurrentBounds()
    {
        var bounds = new WindowBounds();
        if (_appWindow is null)
        {
            return bounds;
        }

        if (_appWindow.Presenter is OverlappedPresenter overlapped &&
            overlapped.State == OverlappedPresenterState.Maximized)
        {
            bounds.IsMaximized = true;
            var prev = _isCompactOverlay
                ? _coordinator.Settings.CompactOverlayBounds
                : _coordinator.Settings.MainWindowBounds;
            bounds.X = prev.X;
            bounds.Y = prev.Y;
            bounds.Width = prev.Width > 0 ? prev.Width : 1120;
            bounds.Height = prev.Height > 0 ? prev.Height : 740;
            bounds.HasPosition = prev.HasPosition;
            return bounds;
        }

        bounds.X = _appWindow.Position.X;
        bounds.Y = _appWindow.Position.Y;
        bounds.Width = _appWindow.Size.Width;
        bounds.Height = _appWindow.Size.Height;
        bounds.HasPosition = true;
        bounds.IsMaximized = false;
        return bounds;
    }

    private static RectInt32 EnsureOnScreen(RectInt32 rect)
    {
        var display = DisplayArea.GetFromRect(rect, DisplayAreaFallback.Primary);
        var work = display.WorkArea;
        var w = Math.Min(rect.Width, work.Width);
        var h = Math.Min(rect.Height, work.Height);
        var x = Math.Clamp(rect.X, work.X, Math.Max(work.X, work.X + work.Width - w));
        var y = Math.Clamp(rect.Y, work.Y, Math.Max(work.Y, work.Y + work.Height - h));
        return new RectInt32(x, y, w, h);
    }
}
