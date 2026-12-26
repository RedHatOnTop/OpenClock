using System.Text.Json;
using System.Text.Json.Serialization;
using OpenClock.Core.Models;

namespace OpenClock.Core.Services;

public sealed class PersistenceService
{
    public static string DefaultFilePath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OpenClock",
            "state.json");

    public static JsonSerializerOptions SerializerOptions { get; } = CreateSerializerOptions();

    private readonly string _filePath;
    private readonly object _sync = new();

    public PersistenceService(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath) ? DefaultFilePath : Path.GetFullPath(filePath);
    }

    public string FilePath => _filePath;

    public AppState Load()
    {
        lock (_sync)
        {
            if (!File.Exists(_filePath))
            {
                return AppState.CreateDefault();
            }

            try
            {
                var json = File.ReadAllText(_filePath);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return AppState.CreateDefault();
                }

                var state = JsonSerializer.Deserialize<AppState>(json, SerializerOptions);
                return Normalize(state);
            }
            catch (Exception)
            {
                BackupCorruptFileSafe();
                return AppState.CreateDefault();
            }
        }
    }

    public Task<AppState> LoadAsync(CancellationToken cancellationToken = default) =>
        Task.Run(Load, cancellationToken);

    public void Save(AppState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        lock (_sync)
        {
            SaveUnlocked(state);
        }
    }

    public Task SaveAsync(AppState state, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        return Task.Run(() => Save(state), cancellationToken);
    }

    public AppState MutateAndSave(Action<AppState> mutator)
    {
        ArgumentNullException.ThrowIfNull(mutator);

        lock (_sync)
        {
            var state = LoadUnlockedForMutation();
            mutator(state);
            SaveUnlocked(state);
            return state;
        }
    }

    private AppState LoadUnlockedForMutation()
    {
        if (!File.Exists(_filePath))
        {
            return AppState.CreateDefault();
        }

        try
        {
            var json = File.ReadAllText(_filePath);
            if (string.IsNullOrWhiteSpace(json))
            {
                return AppState.CreateDefault();
            }

            return Normalize(JsonSerializer.Deserialize<AppState>(json, SerializerOptions));
        }
        catch (Exception)
        {
            BackupCorruptFileSafe();
            return AppState.CreateDefault();
        }
    }

    private void SaveUnlocked(AppState state)
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        state.SavedAtUtc = DateTimeOffset.UtcNow;
        var json = JsonSerializer.Serialize(state, SerializerOptions);
        var tempPath = $"{_filePath}.tmp.{Guid.NewGuid():N}";

        try
        {
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(fs, System.Text.Encoding.UTF8))
            {
                writer.Write(json);
                writer.Flush();
                fs.Flush(flushToDisk: true);
            }

            const int maxRetries = 4;
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(tempPath, _filePath, overwrite: true);
                    break;
                }
                catch (IOException) when (attempt < maxRetries)
                {
                    Thread.Sleep(25 * attempt);
                }
                catch (UnauthorizedAccessException) when (attempt < maxRetries)
                {
                    Thread.Sleep(25 * attempt);
                }
            }
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Best effort temp cleanup.
            }
        }
    }

    private void BackupCorruptFileSafe()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return;
            }

            var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff");
            var backupPath = $"{_filePath}.corrupt.{stamp}";
            File.Move(_filePath, backupPath, overwrite: true);
        }
        catch
        {
            // Ignore backup failure; caller returns clean default state.
        }
    }

    private static AppState Normalize(AppState? state)
    {
        if (state is null)
        {
            return AppState.CreateDefault();
        }

        state.Timers ??= new List<TimerItem>();
        state.Alarms ??= new List<AlarmItem>();
        state.Stopwatch ??= new StopwatchSnapshot();
        state.Stopwatch.Laps ??= new List<StopwatchLap>();
        state.WorldCities ??= new List<WorldCity>();
        state.Focus ??= new FocusState();
        state.Focus.History ??= new List<FocusSessionRecord>();
        state.Focus.ActivePlanBlocks ??= new List<FocusBlockPlan>();
        state.Tasks ??= new List<TaskItem>();
        state.Settings ??= new AppSettings();
        state.Settings.MainWindowBounds ??= new WindowBounds();
        state.Settings.CompactOverlayBounds ??= new WindowBounds { Width = 340, Height = 200 };
        state.Settings.DefaultTimerSoundId = SoundCatalog.NormalizeId(state.Settings.DefaultTimerSoundId, SoundCatalog.DefaultTimerSoundId);
        state.Settings.DefaultAlarmSoundId = SoundCatalog.NormalizeId(state.Settings.DefaultAlarmSoundId, SoundCatalog.DefaultAlarmSoundId);
        state.Settings.DefaultFocusSoundId = SoundCatalog.NormalizeId(state.Settings.DefaultFocusSoundId, SoundCatalog.DefaultFocusSoundId);
        return state;
    }

    private static JsonSerializerOptions CreateSerializerOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
