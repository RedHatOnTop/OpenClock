using System.Security;
using Microsoft.Win32;
using Microsoft.Windows.AppNotifications;

namespace OpenClock.Services;

public sealed record NotificationBannerRequest(
    string Kind,
    Guid ItemId,
    string Title,
    string Message,
    string? PrimaryActionLabel = null,
    string? PrimaryActionId = null,
    string? SecondaryActionLabel = null,
    string? SecondaryActionId = null);

public sealed record NotificationActionEventArgs(
    string Kind,
    Guid ItemId,
    string ActionId);

public sealed class NotificationService : IDisposable
{
    public const string AppUserModelId = "OpenClock.App";

    private readonly LogService _log;
    private bool _toastRegistered;
    private bool _disposed;

    public event EventHandler<NotificationBannerRequest>? InAppBannerRequested;
    public event EventHandler<NotificationActionEventArgs>? ActionInvoked;

    public NotificationService(LogService log)
    {
        _log = log;
    }

    public bool IsToastRegistered => _toastRegistered;

    public void Initialize()
    {
        RegisterAppUserModelIdSafe();
        try
        {
            var manager = AppNotificationManager.Default;
            manager.NotificationInvoked += OnToastInvoked;
            manager.Register();
            _toastRegistered = true;
            _log.Info("AppNotificationManager registered successfully.");
        }
        catch (Exception ex)
        {
            _toastRegistered = false;
            _log.Warn($"Toast notification registration unavailable; falling back to in-app banners. {ex.Message}");
        }
    }

    public void RaiseAlarmNotification(Guid alarmId, string title, string message, bool notificationsEnabled = true)
    {
        var banner = new NotificationBannerRequest(
            Kind: "alarm",
            ItemId: alarmId,
            Title: title,
            Message: message,
            PrimaryActionLabel: "다시 알림",
            PrimaryActionId: "snooze",
            SecondaryActionLabel: "해제",
            SecondaryActionId: "dismiss");

        // Always raise in-app banner so active users see immediate dismiss/snooze controls.
        InAppBannerRequested?.Invoke(this, banner);

        if (notificationsEnabled)
        {
            TryShowToast(
                scenario: "alarm",
                kind: "alarm",
                itemId: alarmId,
                title: title,
                message: message,
                actions: new[]
                {
                    ("다시 알림", "snooze"),
                    ("해제", "dismiss"),
                });
        }
    }

    public void RaiseTimerNotification(Guid timerId, string title, string message, bool notificationsEnabled = true)
    {
        var banner = new NotificationBannerRequest(
            Kind: "timer",
            ItemId: timerId,
            Title: title,
            Message: message,
            PrimaryActionLabel: "+1분",
            PrimaryActionId: "add1m",
            SecondaryActionLabel: "닫기",
            SecondaryActionId: "dismiss");

        InAppBannerRequested?.Invoke(this, banner);

        if (notificationsEnabled)
        {
            TryShowToast(
                scenario: "alarm",
                kind: "timer",
                itemId: timerId,
                title: title,
                message: message,
                actions: new[]
                {
                    ("+1분", "add1m"),
                    ("닫기", "dismiss"),
                });
        }
    }

    public void RaiseFocusNotification(string title, string message, bool notificationsEnabled = true)
    {
        var banner = new NotificationBannerRequest(
            Kind: "focus",
            ItemId: Guid.Empty,
            Title: title,
            Message: message,
            PrimaryActionLabel: "확인",
            PrimaryActionId: "dismiss");

        InAppBannerRequested?.Invoke(this, banner);

        if (notificationsEnabled)
        {
            TryShowToast(
                scenario: "reminder",
                kind: "focus",
                itemId: Guid.Empty,
                title: title,
                message: message,
                actions: Array.Empty<(string, string)>());
        }
    }

    public void InvokeBannerAction(string kind, Guid itemId, string actionId)
    {
        ActionInvoked?.Invoke(this, new NotificationActionEventArgs(kind, itemId, actionId));
    }

    private void TryShowToast(
        string scenario,
        string kind,
        Guid itemId,
        string title,
        string message,
        IReadOnlyList<(string Label, string ActionId)> actions)
    {
        if (!_toastRegistered)
        {
            return;
        }

        try
        {
            var escTitle = SecurityElement.Escape(title) ?? title;
            var escMsg = SecurityElement.Escape(message) ?? message;
            var launchArgs = SecurityElement.Escape($"kind={kind}&id={itemId:D}&action=open");

            var actionsXml = string.Empty;
            if (actions.Count > 0)
            {
                var buttons = actions.Select(a =>
                {
                    var label = SecurityElement.Escape(a.Label) ?? a.Label;
                    var args = SecurityElement.Escape($"kind={kind}&id={itemId:D}&action={a.ActionId}");
                    return $"<action content=\"{label}\" arguments=\"{args}\" activationType=\"foreground\"/>";
                });
                actionsXml = $"<actions>{string.Join(string.Empty, buttons)}</actions>";
            }

            var xml =
                $"<toast scenario=\"{scenario}\" launch=\"{launchArgs}\">" +
                "<visual><binding template=\"ToastGeneric\">" +
                $"<text>{escTitle}</text>" +
                $"<text>{escMsg}</text>" +
                "</binding></visual>" +
                actionsXml +
                "<audio silent=\"true\"/>" +
                "</toast>";

            AppNotificationManager.Default.Show(new AppNotification(xml));
        }
        catch (Exception ex)
        {
            _log.Warn($"Failed to display toast notification (in-app banner already shown): {ex.Message}");
        }
    }

    private void OnToastInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        try
        {
            var parsed = ParseArguments(args.Argument);
            if (parsed.TryGetValue("kind", out var kind) &&
                parsed.TryGetValue("action", out var action))
            {
                Guid.TryParse(parsed.GetValueOrDefault("id"), out var id);
                ActionInvoked?.Invoke(this, new NotificationActionEventArgs(kind, id, action));
            }
        }
        catch (Exception ex)
        {
            _log.Error("Error handling toast activation.", ex);
        }
    }

    private void RegisterAppUserModelIdSafe()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{AppUserModelId}");
            key?.SetValue("DisplayName", "시계 (OpenClock)", RegistryValueKind.String);
            key?.SetValue("ShowInSettings", 1, RegistryValueKind.DWord);

            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "OpenClock.png");
            if (key is not null && File.Exists(iconPath))
            {
                key.SetValue("IconUri", iconPath, RegistryValueKind.String);
                key.SetValue("IconBackgroundColor", "00000000", RegistryValueKind.String);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not register HKCU AUMID: {ex.Message}");
        }
    }

    private static Dictionary<string, string> ParseArguments(string? raw)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return map;
        }

        foreach (var pair in raw.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            if (idx > 0 && idx < pair.Length - 1)
            {
                map[pair[..idx]] = pair[(idx + 1)..];
            }
        }

        return map;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_toastRegistered)
        {
            try
            {
                AppNotificationManager.Default.NotificationInvoked -= OnToastInvoked;
                AppNotificationManager.Default.Unregister();
            }
            catch
            {
            }
        }
    }
}
