using Microsoft.UI.Dispatching;
using OpenClock.Core.Services;

namespace OpenClock.Services;

/// <summary>
/// Central service hub shared by MainWindow and all Page views.
/// </summary>
public sealed class AppServices : IDisposable
{
    private readonly DispatcherQueueTimer? _tickTimer;
    private bool _disposed;

    public LogService Log { get; }
    public AppStateCoordinator Coordinator { get; }
    public AudioService Audio { get; }
    public NotificationService Notifications { get; }
    public ThemeService Theme { get; }
    public WindowService Window { get; }

    public TimerEngine Timers => Coordinator.Timers;
    public AlarmScheduler Alarms => Coordinator.Alarms;
    public StopwatchEngine Stopwatch => Coordinator.Stopwatch;
    public WorldClockService WorldClock => Coordinator.WorldClock;
    public FocusEngine Focus => Coordinator.Focus;

    public AppServices(DispatcherQueue? dispatcherQueue = null)
    {
        Log = new LogService();
        Coordinator = new AppStateCoordinator();
        Coordinator.Load();

        Audio = new AudioService(Log);
        Audio.EnsureSoundsGenerated();

        Notifications = new NotificationService(Log);
        Notifications.Initialize();

        Theme = new ThemeService(Coordinator);
        Window = new WindowService(Coordinator, Log);

        Coordinator.Timers.TimerCompleted += OnTimerCompleted;
        Coordinator.Alarms.AlarmTriggered += OnAlarmTriggered;
        Coordinator.Focus.PhaseCompleted += OnFocusPhaseCompleted;
        Notifications.ActionInvoked += OnNotificationAction;

        if (dispatcherQueue is not null)
        {
            _tickTimer = dispatcherQueue.CreateTimer();
            _tickTimer.Interval = TimeSpan.FromMilliseconds(200);
            _tickTimer.IsRepeating = true;
            _tickTimer.Tick += (_, _) => Coordinator.Tick();
            _tickTimer.Start();
        }
    }

    public static AppServices Current => App.Services;

    private void OnTimerCompleted(object? sender, Core.Models.TimerItem timer)
    {
        var settings = Coordinator.Settings;
        if (settings.SoundEnabled)
        {
            Audio.Play(timer.SoundId, loop: true);
        }

        Notifications.RaiseTimerNotification(
            timer.Id,
            "타이머 종료",
            $"'{timer.Name}' 타이머가 완료되었습니다.",
            settings.NotificationsEnabled);
    }

    private void OnAlarmTriggered(object? sender, AlarmTriggeredEventArgs args)
    {
        var settings = Coordinator.Settings;
        if (settings.SoundEnabled)
        {
            Audio.Play(args.Alarm.SoundId, loop: true);
        }

        var subtitle = args.IsSnooze
            ? $"'{args.Alarm.Name}' 다시 알림"
            : $"'{args.Alarm.Name}' ({Core.Formatting.TimeFormatter.FormatClockTimeKo(args.Alarm.Hour24, args.Alarm.Minute, settings.Use24HourFormat)})";

        Notifications.RaiseAlarmNotification(
            args.Alarm.Id,
            "알람",
            subtitle,
            settings.NotificationsEnabled);
    }

    private void OnFocusPhaseCompleted(object? sender, FocusPhaseCompletedEventArgs args)
    {
        var settings = Coordinator.Settings;
        if (settings.SoundEnabled)
        {
            Audio.PlayPreview(Coordinator.Focus.State.SelectedSoundId);
        }

        string title;
        string msg;
        if (args.SessionCompleted)
        {
            title = "집중 세션 완료";
            msg = "계획한 집중 세션을 모두 마쳤습니다.";
        }
        else if (args.NextPhase == Core.Models.FocusPhase.ShortBreak || args.NextPhase == Core.Models.FocusPhase.LongBreak)
        {
            title = "휴식 시간";
            msg = "집중 블록을 완료했습니다. 잠시 휴식을 취하세요.";
        }
        else
        {
            title = "집중 시작";
            msg = "휴식이 끝났습니다. 다음 집중 블록을 시작합니다.";
        }

        Notifications.RaiseFocusNotification(title, msg, settings.NotificationsEnabled);
    }

    private void OnNotificationAction(object? sender, NotificationActionEventArgs args)
    {
        Audio.Stop();

        if (string.Equals(args.Kind, "alarm", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(args.ActionId, "snooze", StringComparison.OrdinalIgnoreCase))
            {
                Alarms.Snooze(args.ItemId);
            }
            else if (string.Equals(args.ActionId, "dismiss", StringComparison.OrdinalIgnoreCase))
            {
                Alarms.Dismiss(args.ItemId);
            }
        }
        else if (string.Equals(args.Kind, "timer", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(args.ActionId, "add1m", StringComparison.OrdinalIgnoreCase))
            {
                Timers.AddOneMinute(args.ItemId);
            }
            else if (string.Equals(args.ActionId, "dismiss", StringComparison.OrdinalIgnoreCase))
            {
                Timers.DismissCompleted(args.ItemId);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _tickTimer?.Stop();

        Coordinator.Timers.TimerCompleted -= OnTimerCompleted;
        Coordinator.Alarms.AlarmTriggered -= OnAlarmTriggered;
        Coordinator.Focus.PhaseCompleted -= OnFocusPhaseCompleted;
        Notifications.ActionInvoked -= OnNotificationAction;

        Coordinator.SaveNow();
        Audio.Dispose();
        Notifications.Dispose();
    }
}
