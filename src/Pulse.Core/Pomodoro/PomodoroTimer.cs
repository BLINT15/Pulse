using Pulse.Core.Settings;

namespace Pulse.Core.Pomodoro;

public enum PomodoroPhase { Idle, Focus, ShortBreak, LongBreak }

/// <summary>What the timer shows now. <see cref="Remaining"/> counts down only while <see cref="Running"/>.</summary>
public sealed record PomodoroState(
    PomodoroPhase Phase,
    bool Running,
    TimeSpan Remaining,
    TimeSpan Length,
    int CompletedToday,
    int FocusInCycle,
    int LongBreakEvery)
{
    public bool IsBreak => Phase is PomodoroPhase.ShortBreak or PomodoroPhase.LongBreak;

    /// <summary>0 at the start of the phase, 1 at its end.</summary>
    public double Progress => Length <= TimeSpan.Zero ? 0 : Math.Clamp(1 - Remaining / Length, 0, 1);

    /// <summary>Whole seconds left, rounded up (as a countdown shows them: 24:59 right after the start).</summary>
    public int SecondsLeft => (int)Math.Ceiling(Remaining.TotalSeconds - 1e-9);

    /// <summary>"24:59", or "1:05:00" above an hour.</summary>
    public string Clock
    {
        get
        {
            int s = Math.Max(0, SecondsLeft);
            return s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60:00}:{s % 60:00}";
        }
    }
}

/// <summary>A phase ended (by time or skipped) and the next one began.</summary>
public sealed record PomodoroTransition(PomodoroPhase Ended, PomodoroPhase Next, bool NextRunning, bool Completed);

/// <summary>
/// The Pomodoro state machine: focus, short break, focus, ..., long break after every
/// <see cref="PomodoroSettings.LongBreakEvery"/> focus periods. Pure logic on an injected clock,
/// so it can be tested without waiting; not thread-safe (see PomodoroService).
/// </summary>
public sealed class PomodoroTimer
{
    private readonly Func<TimeSpan> _clock;
    private readonly Func<DateOnly> _today;
    private PomodoroSettings _settings;
    private PomodoroPhase _phase = PomodoroPhase.Idle;
    private TimeSpan _length;
    private TimeSpan _remaining;      // while paused
    private TimeSpan _endsAt;         // while running (clock time)
    private bool _running;
    private int _completedToday;
    private DateOnly _day;
    private int _focusInCycle;

    /// <param name="clock">Monotonic time.</param>
    /// <param name="today">The local date (the "completed today" count restarts every day).</param>
    public PomodoroTimer(PomodoroSettings settings, Func<TimeSpan> clock, Func<DateOnly> today)
    {
        _settings = settings;
        _clock = clock;
        _today = today;
        _day = today();
        _length = _remaining = LengthOf(PomodoroPhase.Focus);
    }

    public PomodoroState State
    {
        get
        {
            RollDay();
            var remaining = _running ? Max(TimeSpan.Zero, _endsAt - _clock()) : _remaining;
            return new PomodoroState(_phase, _running, remaining, _length, _completedToday, _focusInCycle, _settings.LongBreakEvery);
        }
    }

    /// <summary>When the running phase ends (clock time); null when nothing runs.</summary>
    public TimeSpan? EndsAt => _running ? _endsAt : null;

    /// <summary>New durations apply to the next phase; an idle timer shows the new focus length at once.</summary>
    public void Configure(PomodoroSettings settings)
    {
        _settings = settings;
        if (_phase == PomodoroPhase.Idle) _length = _remaining = LengthOf(PomodoroPhase.Focus);
    }

    /// <summary>Idle: start focusing. Paused: go on.</summary>
    public void Start()
    {
        if (_running) return;
        if (_phase == PomodoroPhase.Idle)
        {
            _phase = PomodoroPhase.Focus;
            _length = _remaining = LengthOf(PomodoroPhase.Focus);
        }
        _endsAt = _clock() + _remaining;
        _running = true;
    }

    public void Pause()
    {
        if (!_running) return;
        _remaining = Max(TimeSpan.Zero, _endsAt - _clock());
        _running = false;
    }

    public void Toggle()
    {
        if (_running) Pause();
        else Start();
    }

    /// <summary>Ends the current phase now; a skipped focus period does not count as completed.</summary>
    public PomodoroTransition? Skip() => _phase == PomodoroPhase.Idle ? null : Advance(completed: false);

    /// <summary>Back to the start: idle, a full focus period, a new cycle.</summary>
    public void Reset()
    {
        _phase = PomodoroPhase.Idle;
        _running = false;
        _focusInCycle = 0;
        _length = _remaining = LengthOf(PomodoroPhase.Focus);
    }

    /// <summary>Call often enough (at <see cref="EndsAt"/>): moves on when the running phase is over.</summary>
    public PomodoroTransition? Tick()
    {
        RollDay();
        if (!_running || _clock() < _endsAt) return null;
        return Advance(completed: true);
    }

    private PomodoroTransition Advance(bool completed)
    {
        var ended = _phase;
        PomodoroPhase next;
        bool run;
        if (ended == PomodoroPhase.Focus)
        {
            if (completed) _completedToday++;
            // A skipped focus period still moves the cycle on, so skipping keeps the rhythm.
            _focusInCycle++;
            if (_focusInCycle >= _settings.LongBreakEvery)
            {
                next = PomodoroPhase.LongBreak;
                _focusInCycle = 0;
            }
            else
            {
                next = PomodoroPhase.ShortBreak;
            }
            run = _settings.AutoStartBreaks;
        }
        else
        {
            next = PomodoroPhase.Focus;
            run = _settings.AutoStartFocus;
        }

        // A late tick (sleep, busy machine) starts the next phase now, not in the past.
        _phase = next;
        _length = _remaining = LengthOf(next);
        _running = false;
        if (run) Start();
        return new PomodoroTransition(ended, next, run, completed);
    }

    private TimeSpan LengthOf(PomodoroPhase phase) => TimeSpan.FromMinutes(phase switch
    {
        PomodoroPhase.ShortBreak => _settings.ShortBreakMinutes,
        PomodoroPhase.LongBreak => _settings.LongBreakMinutes,
        _ => _settings.FocusMinutes,
    });

    private void RollDay()
    {
        var today = _today();
        if (today == _day) return;
        _day = today;
        _completedToday = 0;
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
}
