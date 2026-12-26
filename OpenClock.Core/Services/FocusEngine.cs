using OpenClock.Core.Models;
using OpenClock.Core.Time;

namespace OpenClock.Core.Services;

public sealed record FocusPhaseCompletedEventArgs(
    FocusPhase CompletedPhase,
    FocusPhase NextPhase,
    int CreditedFocusMinutes,
    bool SessionCompleted);

public sealed class FocusEngine
{
    private readonly IClock _clock;
    private readonly object _sync = new();
    private FocusState _state = new();
    private readonly List<TaskItem> _tasks = new();

    public event EventHandler? StateChanged;
    public event EventHandler<FocusPhaseCompletedEventArgs>? PhaseCompleted;

    public FocusEngine(IClock? clock = null)
    {
        _clock = clock ?? SystemClock.Instance;
        _state.CurrentTrackingDateKey = DateKey(_clock.LocalNow);
    }

    public FocusState State
    {
        get
        {
            lock (_sync)
            {
                EnsureCurrentDayUnlocked();
                return _state.Clone();
            }
        }
    }

    public IReadOnlyList<TaskItem> Tasks
    {
        get
        {
            lock (_sync)
            {
                return _tasks.OrderBy(t => t.IsCompleted).ThenBy(t => t.SortOrder).Select(t => t.Clone()).ToList();
            }
        }
    }

    public void LoadFrom(FocusState focusState, IEnumerable<TaskItem> tasks)
    {
        ArgumentNullException.ThrowIfNull(focusState);
        ArgumentNullException.ThrowIfNull(tasks);
        lock (_sync)
        {
            _state = focusState.Clone();
            _state.DailyGoalMinutes = Math.Clamp(_state.DailyGoalMinutes <= 0 ? 120 : _state.DailyGoalMinutes, 15, 720);
            _state.FocusBlockMinutes = Math.Clamp(_state.FocusBlockMinutes <= 0 ? 25 : _state.FocusBlockMinutes, 5, 180);
            _state.ShortBreakMinutes = Math.Clamp(_state.ShortBreakMinutes <= 0 ? 5 : _state.ShortBreakMinutes, 1, 60);
            _state.LongBreakMinutes = Math.Clamp(_state.LongBreakMinutes <= 0 ? 15 : _state.LongBreakMinutes, 5, 90);
            _state.DefaultSessionMinutes = Math.Clamp(_state.DefaultSessionMinutes <= 0 ? 30 : _state.DefaultSessionMinutes, 5, 240);
            _state.SelectedSoundId = SoundCatalog.NormalizeId(_state.SelectedSoundId, SoundCatalog.DefaultFocusSoundId);
            EnsureCurrentDayUnlocked();

            _tasks.Clear();
            foreach (var task in tasks.OrderBy(t => t.SortOrder))
            {
                _tasks.Add(task.Clone());
            }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public (FocusState Focus, List<TaskItem> Tasks) Snapshot()
    {
        lock (_sync)
        {
            EnsureCurrentDayUnlocked();
            return (_state.Clone(), _tasks.OrderBy(t => t.SortOrder).Select(t => t.Clone()).ToList());
        }
    }

    public FocusSessionPlan PlanSession(int totalMinutes, bool skipBreaks)
    {
        int focusBlock;
        int shortBreak;
        lock (_sync)
        {
            focusBlock = Math.Clamp(_state.FocusBlockMinutes, 5, 180);
            shortBreak = Math.Clamp(_state.ShortBreakMinutes, 1, 60);
        }

        return BuildPlan(totalMinutes, skipBreaks, focusBlock, shortBreak);
    }

    public static FocusSessionPlan BuildPlan(
        int totalMinutes,
        bool skipBreaks,
        int focusBlockMinutes = 25,
        int shortBreakMinutes = 5)
    {
        totalMinutes = Math.Clamp(totalMinutes, 5, 240);
        focusBlockMinutes = Math.Clamp(focusBlockMinutes, 5, 180);
        shortBreakMinutes = Math.Clamp(shortBreakMinutes, 1, 60);

        var blocks = new List<FocusBlockPlan>();
        if (skipBreaks || totalMinutes <= focusBlockMinutes)
        {
            blocks.Add(new FocusBlockPlan(FocusPhase.Focus, TimeSpan.FromMinutes(totalMinutes), 0));
            return new FocusSessionPlan(totalMinutes, skipBreaks, 1, 0, blocks);
        }

        // Standard Pomodoro-like split: 25m focus + 5m break chunks across totalMinutes.
        var cycleMinutes = focusBlockMinutes + shortBreakMinutes;
        var remaining = totalMinutes;
        var focusCount = 0;
        var breakCount = 0;
        var index = 0;

        while (remaining > 0)
        {
            if (remaining <= focusBlockMinutes + shortBreakMinutes)
            {
                blocks.Add(new FocusBlockPlan(FocusPhase.Focus, TimeSpan.FromMinutes(remaining), index++));
                focusCount++;
                break;
            }

            blocks.Add(new FocusBlockPlan(FocusPhase.Focus, TimeSpan.FromMinutes(focusBlockMinutes), index++));
            focusCount++;
            blocks.Add(new FocusBlockPlan(FocusPhase.ShortBreak, TimeSpan.FromMinutes(shortBreakMinutes), index++));
            breakCount++;
            remaining -= cycleMinutes;
        }

        return new FocusSessionPlan(totalMinutes, skipBreaks, focusCount, breakCount, blocks);
    }

    public FocusSessionPlan StartSession(int totalMinutes, bool skipBreaks)
    {
        var nowUtc = _clock.UtcNow;
        FocusSessionPlan plan;
        lock (_sync)
        {
            EnsureCurrentDayUnlocked();
            plan = BuildPlan(totalMinutes, skipBreaks, _state.FocusBlockMinutes, _state.ShortBreakMinutes);
            _state.DefaultSessionMinutes = plan.TotalMinutes;
            _state.SkipBreaks = skipBreaks;
            _state.PlannedTotalMinutes = plan.TotalMinutes;
            _state.ActivePlanBlocks = plan.Blocks.ToList();
            _state.CurrentBlockIndex = 0;

            var first = plan.Blocks[0];
            _state.ActivePhase = first.Phase;
            _state.PhaseDuration = first.Duration;
            _state.PhaseRemaining = first.Duration;
            _state.PhaseTargetEndUtc = nowUtc + first.Duration;
            _state.IsRunning = true;
            _state.IsPaused = false;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return plan;
    }

    public void Pause()
    {
        var nowUtc = _clock.UtcNow;
        var changed = false;
        lock (_sync)
        {
            if (_state.ActivePhase != FocusPhase.Idle && _state.IsRunning)
            {
                var remaining = _state.PhaseTargetEndUtc.HasValue
                    ? _state.PhaseTargetEndUtc.Value - nowUtc
                    : _state.PhaseRemaining;
                _state.PhaseRemaining = remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
                _state.PhaseTargetEndUtc = null;
                _state.IsRunning = false;
                _state.IsPaused = true;
                changed = true;
            }
        }

        if (changed)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Resume()
    {
        var nowUtc = _clock.UtcNow;
        var changed = false;
        lock (_sync)
        {
            if (_state.ActivePhase != FocusPhase.Idle && _state.IsPaused && _state.PhaseRemaining > TimeSpan.Zero)
            {
                _state.PhaseTargetEndUtc = nowUtc + _state.PhaseRemaining;
                _state.IsRunning = true;
                _state.IsPaused = false;
                changed = true;
            }
        }

        if (changed)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void ResetSession()
    {
        lock (_sync)
        {
            _state.ActivePhase = FocusPhase.Idle;
            _state.IsRunning = false;
            _state.IsPaused = false;
            _state.PlannedTotalMinutes = 0;
            _state.CurrentBlockIndex = 0;
            _state.ActivePlanBlocks.Clear();
            _state.PhaseDuration = TimeSpan.Zero;
            _state.PhaseRemaining = TimeSpan.Zero;
            _state.PhaseTargetEndUtc = null;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public FocusPhaseCompletedEventArgs? SkipPhase()
    {
        FocusPhaseCompletedEventArgs? result;
        lock (_sync)
        {
            if (_state.ActivePhase == FocusPhase.Idle)
            {
                return null;
            }

            result = CompleteCurrentBlockUnlocked(creditMinutes: false);
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        if (result is not null)
        {
            PhaseCompleted?.Invoke(this, result);
        }

        return result;
    }

    public FocusPhaseCompletedEventArgs? Tick()
    {
        var nowUtc = _clock.UtcNow;
        FocusPhaseCompletedEventArgs? completed = null;
        var dayRolledOver = false;

        lock (_sync)
        {
            dayRolledOver = EnsureCurrentDayUnlocked();

            if (_state.ActivePhase == FocusPhase.Idle || !_state.IsRunning || !_state.PhaseTargetEndUtc.HasValue)
            {
                // Still notify if midnight rolled over.
            }
            else
            {
                var remaining = _state.PhaseTargetEndUtc.Value - nowUtc;
                if (remaining <= TimeSpan.Zero)
                {
                    completed = CompleteCurrentBlockUnlocked(creditMinutes: true);
                }
                else
                {
                    _state.PhaseRemaining = remaining;
                }
            }
        }

        if (dayRolledOver || completed is not null)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        if (completed is not null)
        {
            PhaseCompleted?.Invoke(this, completed);
        }

        return completed;
    }

    public TimeSpan GetDisplayRemaining()
    {
        lock (_sync)
        {
            if (_state.ActivePhase == FocusPhase.Idle)
            {
                return TimeSpan.FromMinutes(_state.DefaultSessionMinutes);
            }

            if (_state.IsRunning && _state.PhaseTargetEndUtc.HasValue)
            {
                var rem = _state.PhaseTargetEndUtc.Value - _clock.UtcNow;
                return rem > TimeSpan.Zero ? rem : TimeSpan.Zero;
            }

            return _state.PhaseRemaining > TimeSpan.Zero ? _state.PhaseRemaining : TimeSpan.Zero;
        }
    }

    public void RecordCompletedMinutes(int minutes)
    {
        if (minutes <= 0)
        {
            return;
        }

        lock (_sync)
        {
            EnsureCurrentDayUnlocked();
            CreditFocusMinutesUnlocked(minutes);
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetDailyGoal(int minutes)
    {
        lock (_sync)
        {
            EnsureCurrentDayUnlocked();
            _state.DailyGoalMinutes = Math.Clamp(minutes, 15, 720);
            UpdateStreakIfGoalMetUnlocked();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetSelectedSound(string soundId)
    {
        lock (_sync)
        {
            _state.SelectedSoundId = SoundCatalog.NormalizeId(soundId, SoundCatalog.DefaultFocusSoundId);
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetSkipBreaks(bool skipBreaks)
    {
        lock (_sync)
        {
            _state.SkipBreaks = skipBreaks;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetDefaultSessionMinutes(int minutes)
    {
        lock (_sync)
        {
            _state.DefaultSessionMinutes = Math.Clamp(minutes, 5, 240);
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    // --- Task CRUD ---

    public TaskItem AddTask(string title, bool selectForFocus = false)
    {
        var now = _clock.UtcNow;
        TaskItem created;
        lock (_sync)
        {
            var nextOrder = _tasks.Count == 0 ? 0 : _tasks.Max(t => t.SortOrder) + 1;
            var task = new TaskItem
            {
                Id = Guid.NewGuid(),
                Title = title.Trim(),
                IsCompleted = false,
                IsSelectedForFocus = selectForFocus,
                SortOrder = nextOrder,
                CreatedAtUtc = now,
            };

            if (selectForFocus)
            {
                foreach (var existing in _tasks)
                {
                    existing.IsSelectedForFocus = false;
                }

                _state.ActiveTaskId = task.Id;
            }

            _tasks.Add(task);
            created = task.Clone();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return created;
    }

    public TaskItem? UpdateTaskTitle(Guid id, string title)
    {
        TaskItem? updated;
        lock (_sync)
        {
            var task = _tasks.FirstOrDefault(t => t.Id == id);
            if (task is null)
            {
                return null;
            }

            task.Title = title.Trim();
            updated = task.Clone();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public TaskItem? ToggleTaskComplete(Guid id)
    {
        var now = _clock.UtcNow;
        TaskItem? updated;
        lock (_sync)
        {
            var task = _tasks.FirstOrDefault(t => t.Id == id);
            if (task is null)
            {
                return null;
            }

            task.IsCompleted = !task.IsCompleted;
            task.CompletedAtUtc = task.IsCompleted ? now : null;
            if (task.IsCompleted && task.IsSelectedForFocus)
            {
                task.IsSelectedForFocus = false;
                if (_state.ActiveTaskId == task.Id)
                {
                    _state.ActiveTaskId = null;
                }
            }

            updated = task.Clone();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public void SelectTaskForFocus(Guid? id)
    {
        lock (_sync)
        {
            foreach (var task in _tasks)
            {
                task.IsSelectedForFocus = id.HasValue && task.Id == id.Value;
            }

            _state.ActiveTaskId = id.HasValue && _tasks.Any(t => t.Id == id.Value) ? id : null;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool DeleteTask(Guid id)
    {
        bool removed;
        lock (_sync)
        {
            removed = _tasks.RemoveAll(t => t.Id == id) > 0;
            if (removed && _state.ActiveTaskId == id)
            {
                _state.ActiveTaskId = null;
            }
        }

        if (removed)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        return removed;
    }

    private FocusPhaseCompletedEventArgs CompleteCurrentBlockUnlocked(bool creditMinutes)
    {
        var completedPhase = _state.ActivePhase;
        var credited = 0;

        if (creditMinutes && completedPhase == FocusPhase.Focus)
        {
            credited = (int)Math.Round(_state.PhaseDuration.TotalMinutes);
            if (credited > 0)
            {
                CreditFocusMinutesUnlocked(credited);
            }
        }

        var nextIndex = _state.CurrentBlockIndex + 1;
        if (nextIndex < _state.ActivePlanBlocks.Count)
        {
            var next = _state.ActivePlanBlocks[nextIndex];
            _state.CurrentBlockIndex = nextIndex;
            _state.ActivePhase = next.Phase;
            _state.PhaseDuration = next.Duration;
            _state.PhaseRemaining = next.Duration;
            _state.PhaseTargetEndUtc = _clock.UtcNow + next.Duration;
            _state.IsRunning = true;
            _state.IsPaused = false;
            return new FocusPhaseCompletedEventArgs(completedPhase, next.Phase, credited, SessionCompleted: false);
        }

        // All blocks completed.
        _state.ActivePhase = FocusPhase.Idle;
        _state.IsRunning = false;
        _state.IsPaused = false;
        _state.PlannedTotalMinutes = 0;
        _state.CurrentBlockIndex = 0;
        _state.ActivePlanBlocks.Clear();
        _state.PhaseDuration = TimeSpan.Zero;
        _state.PhaseRemaining = TimeSpan.Zero;
        _state.PhaseTargetEndUtc = null;
        return new FocusPhaseCompletedEventArgs(completedPhase, FocusPhase.Idle, credited, SessionCompleted: true);
    }

    private void CreditFocusMinutesUnlocked(int minutes)
    {
        var localNow = _clock.LocalNow;
        var todayKey = DateKey(localNow);
        var activeTask = _state.ActiveTaskId.HasValue
            ? _tasks.FirstOrDefault(t => t.Id == _state.ActiveTaskId.Value)
            : null;

        _state.CompletedMinutesToday += minutes;
        _state.TodayCompletedSessions += 1;
        _state.History.Add(new FocusSessionRecord
        {
            Id = Guid.NewGuid(),
            CompletedAtUtc = _clock.UtcNow,
            LocalDateKey = todayKey,
            CompletedMinutes = minutes,
            TaskId = activeTask?.Id,
            TaskTitle = activeTask?.Title,
        });

        // Cap history size to keep state.json lean.
        if (_state.History.Count > 500)
        {
            _state.History.RemoveRange(0, _state.History.Count - 500);
        }

        UpdateStreakIfGoalMetUnlocked();
    }

    private void UpdateStreakIfGoalMetUnlocked()
    {
        var todayDate = _clock.LocalNow.Date;
        var todayKey = DateKey(todayDate);

        if (_state.CompletedMinutesToday < _state.DailyGoalMinutes)
        {
            return;
        }

        // Already counted today; do not double-increment.
        if (string.Equals(_state.LastGoalCompletedDateKey, todayKey, StringComparison.Ordinal))
        {
            return;
        }

        var yesterdayKey = DateKey(todayDate.AddDays(-1));
        if (string.Equals(_state.LastGoalCompletedDateKey, yesterdayKey, StringComparison.Ordinal))
        {
            _state.StreakDays += 1;
        }
        else
        {
            _state.StreakDays = 1;
        }

        _state.LastGoalCompletedDateKey = todayKey;
    }

    private bool EnsureCurrentDayUnlocked()
    {
        var todayDate = _clock.LocalNow.Date;
        var todayKey = DateKey(todayDate);
        if (string.Equals(_state.CurrentTrackingDateKey, todayKey, StringComparison.Ordinal))
        {
            return false;
        }

        // Day changed: reset daily counters.
        _state.CurrentTrackingDateKey = todayKey;
        _state.CompletedMinutesToday = 0;
        _state.TodayCompletedSessions = 0;

        // If user missed at least one full day since last goal completion, streak resets to 0.
        if (!string.IsNullOrEmpty(_state.LastGoalCompletedDateKey))
        {
            var yesterdayKey = DateKey(todayDate.AddDays(-1));
            if (!string.Equals(_state.LastGoalCompletedDateKey, yesterdayKey, StringComparison.Ordinal) &&
                !string.Equals(_state.LastGoalCompletedDateKey, todayKey, StringComparison.Ordinal))
            {
                _state.StreakDays = 0;
            }
        }

        return true;
    }

    private static string DateKey(DateTimeOffset local) => local.ToString("yyyy-MM-dd");
    private static string DateKey(DateTime localDate) => localDate.ToString("yyyy-MM-dd");
}
