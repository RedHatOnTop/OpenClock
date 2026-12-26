using OpenClock.Core.Models;
using OpenClock.Core.Time;

namespace OpenClock.Core.Services;

/// <summary>
/// Coordinates PersistenceService and all Core engines so every mutation saves immediately and atomically.
/// </summary>
public sealed class AppStateCoordinator
{
    private readonly object _settingsSync = new();
    private AppSettings _settings = new();
    private bool _suppressAutoSave;

    public PersistenceService Persistence { get; }
    public IClock Clock { get; }
    public TimerEngine Timers { get; }
    public AlarmScheduler Alarms { get; }
    public StopwatchEngine Stopwatch { get; }
    public WorldClockService WorldClock { get; }
    public FocusEngine Focus { get; }

    public event EventHandler? SettingsChanged;

    public AppStateCoordinator(PersistenceService? persistence = null, IClock? clock = null)
    {
        Persistence = persistence ?? new PersistenceService();
        Clock = clock ?? SystemClock.Instance;
        Timers = new TimerEngine(Clock);
        Alarms = new AlarmScheduler(Clock);
        Stopwatch = new StopwatchEngine(Clock);
        WorldClock = new WorldClockService(Clock);
        Focus = new FocusEngine(Clock);

        Timers.StateChanged += OnAnyEngineStateChanged;
        Alarms.StateChanged += OnAnyEngineStateChanged;
        Stopwatch.StateChanged += OnAnyEngineStateChanged;
        WorldClock.StateChanged += OnAnyEngineStateChanged;
        Focus.StateChanged += OnAnyEngineStateChanged;
    }

    public AppSettings Settings
    {
        get
        {
            lock (_settingsSync)
            {
                return _settings.Clone();
            }
        }
    }

    public void Load()
    {
        var state = Persistence.Load();
        _suppressAutoSave = true;
        try
        {
            lock (_settingsSync)
            {
                _settings = state.Settings.Clone();
            }

            Timers.LoadFrom(state.Timers);
            Alarms.LoadFrom(state.Alarms);
            Stopwatch.LoadFrom(state.Stopwatch);
            WorldClock.LoadFrom(state.WorldCities);
            Focus.LoadFrom(state.Focus, state.Tasks);
        }
        finally
        {
            _suppressAutoSave = false;
        }
    }

    public void UpdateSettings(Action<AppSettings> mutator)
    {
        ArgumentNullException.ThrowIfNull(mutator);
        lock (_settingsSync)
        {
            mutator(_settings);
            _settings.DefaultTimerSoundId = SoundCatalog.NormalizeId(_settings.DefaultTimerSoundId, SoundCatalog.DefaultTimerSoundId);
            _settings.DefaultAlarmSoundId = SoundCatalog.NormalizeId(_settings.DefaultAlarmSoundId, SoundCatalog.DefaultAlarmSoundId);
            _settings.DefaultFocusSoundId = SoundCatalog.NormalizeId(_settings.DefaultFocusSoundId, SoundCatalog.DefaultFocusSoundId);
            _settings.DefaultSnoozeMinutes = Math.Clamp(_settings.DefaultSnoozeMinutes, 1, 120);
        }

        SaveNow();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    public AppState BuildSnapshot()
    {
        var (focus, tasks) = Focus.Snapshot();
        return new AppState
        {
            SchemaVersion = 1,
            SavedAtUtc = Clock.UtcNow,
            Timers = Timers.Snapshot(),
            Alarms = Alarms.Snapshot(),
            Stopwatch = Stopwatch.Snapshot(),
            WorldCities = WorldClock.Snapshot(),
            Focus = focus,
            Tasks = tasks,
            Settings = Settings,
        };
    }

    public void SaveNow()
    {
        if (_suppressAutoSave)
        {
            return;
        }

        Persistence.Save(BuildSnapshot());
    }

    public void Tick()
    {
        Timers.Tick();
        Alarms.CheckDueAlarms();
        Focus.Tick();
    }

    private void OnAnyEngineStateChanged(object? sender, EventArgs e)
    {
        SaveNow();
    }
}
