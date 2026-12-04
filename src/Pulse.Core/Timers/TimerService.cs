using System.Diagnostics;
using Pulse.Core.Settings;

namespace Pulse.Core.Timers;

/// <summary>Both clocks and the one the user picked.</summary>
public sealed record TimerSnapshot(TimerMode Mode, StopwatchState Stopwatch, TimerState Timer)
{
    /// <summary>
    /// What the taskbar shows: the picked one, unless it stands idle while the other one is in use
    /// (a timer started from the panel still shows when the stopwatch is picked, and the other way round).
    /// </summary>
    public TimerMode Shown => Mode switch
    {
        TimerMode.Stopwatch when Stopwatch.IsIdle && !Timer.IsIdle => TimerMode.Timer,
        TimerMode.Timer when Timer.IsIdle && !Stopwatch.IsIdle => TimerMode.Stopwatch,
        _ => Mode,
    };
}

/// <summary>
/// The stopwatch and the timer for the whole app (any thread may call it). While one of them runs,
/// a timer fires once per displayed second, so the widgets redraw only when a clock changes; when
/// both stand it costs nothing. Events are raised on the caller's or the timer's thread:
/// subscribers post to their own thread without blocking.
/// </summary>
public sealed class TimerService : IDisposable
{
    private static readonly TimeSpan Late = TimeSpan.FromMilliseconds(15);

    private readonly object _lock = new();
    private readonly long _origin = Stopwatch.GetTimestamp();
    private readonly StopwatchClock _stopwatch;
    private readonly TimerClock _timer;
    private readonly Timer _tick;
    private TimerMode _mode;
    private bool _disposed;

    public TimerService(TimerSettings settings)
    {
        _stopwatch = new StopwatchClock(Now);
        _timer = new TimerClock(Now, TimeSpan.FromSeconds(settings.Seconds));
        _mode = settings.Mode;
        _tick = new Timer(_ => OnTick());
    }

    public event Action<TimerSnapshot>? Changed;

    /// <summary>The timer ran out by itself: time for a notification.</summary>
    public event Action<TimerState>? Finished;

    /// <summary>The user picked a mode or a timer length (the app remembers them in the settings).</summary>
    public event Action<TimerMode, TimeSpan>? Chosen;

    public TimerSnapshot State
    {
        get { lock (_lock) return Snapshot(); }
    }

    /// <summary>The settings changed: the picked mode, and the length of a timer that is not in use.</summary>
    public void Configure(TimerSettings settings) => Do(() =>
    {
        _mode = settings.Mode;
        var length = TimeSpan.FromSeconds(settings.Seconds);
        if (_timer.State is { IsIdle: true } t && t.Length != length) _timer.Set(length);
    });

    public void SetMode(TimerMode mode) => Do(() => _mode = mode, chosen: true);

    /// <summary>The taskbar's play button: starts or pauses the clock the taskbar shows.</summary>
    public void Toggle() => Do(() =>
    {
        if (Snapshot().Shown == TimerMode.Timer) _timer.Toggle();
        else _stopwatch.Toggle();
    });

    public void ToggleStopwatch() => Do(_stopwatch.Toggle);

    public void ResetStopwatch() => Do(_stopwatch.Reset);

    public void Lap() => Do(() => _stopwatch.Lap());

    public void ToggleTimer() => Do(_timer.Toggle);

    public void ResetTimer() => Do(_timer.Reset);

    /// <summary>A new timer length; <paramref name="start"/>: it starts at once. The timer becomes the picked mode.</summary>
    public void SetTimer(TimeSpan length, bool start) => Do(() =>
    {
        _timer.Set(length);
        if (start) _timer.Start();
        _mode = TimerMode.Timer;
    }, chosen: true);

    public void AddTime(TimeSpan more) => Do(() => _timer.Add(more));

    private TimeSpan Now() => Stopwatch.GetElapsedTime(_origin);

    private TimerSnapshot Snapshot() => new(_mode, _stopwatch.State, _timer.State);

    private void Do(Action action, bool chosen = false)
    {
        TimerSnapshot state;
        lock (_lock)
        {
            if (_disposed) return;
            action();
            state = Snapshot();
            Schedule(state);
        }
        if (chosen) Invoke(Chosen, state.Mode, state.Timer.Length);
        Invoke(Changed, state);
    }

    private void OnTick()
    {
        TimerSnapshot state;
        bool finished;
        lock (_lock)
        {
            if (_disposed) return;
            finished = _timer.Tick();
            state = Snapshot();
            Schedule(state);
        }
        if (finished)
        {
            Log.Info($"Timer: {TimeText.Length(state.Timer.Length)} ran out");
            Invoke(Finished, state.Timer);
        }
        Invoke(Changed, state);
    }

    /// <summary>Next tick: when a running clock's displayed second changes (a few ms late, so it has changed).</summary>
    private void Schedule(TimerSnapshot state)
    {
        TimeSpan? due = null;
        if (state.Stopwatch.Running)
        {
            var e = state.Stopwatch.Elapsed;
            due = TimeSpan.FromSeconds(Math.Floor(e.TotalSeconds) + 1) - e + Late;
        }
        if (state.Timer.Running)
        {
            var r = state.Timer.Remaining;
            var fraction = r - TimeSpan.FromSeconds(Math.Floor(r.TotalSeconds));
            var timerDue = (r < TimeSpan.FromSeconds(1) ? r : fraction) + Late;
            if (due is null || timerDue < due) due = timerDue;
        }
        if (due is { } d) _tick.Change(d, Timeout.InfiniteTimeSpan);
        else _tick.Change(Timeout.Infinite, Timeout.Infinite);
    }

    private static void Invoke<T>(Action<T>? handlers, T arg)
    {
        if (handlers is null) return;
        foreach (Action<T> handler in handlers.GetInvocationList())
        {
            try { handler(arg); }
            catch (Exception ex) { Log.Error("Timer subscriber failed", ex); }
        }
    }

    private static void Invoke<T1, T2>(Action<T1, T2>? handlers, T1 a, T2 b)
    {
        if (handlers is null) return;
        foreach (Action<T1, T2> handler in handlers.GetInvocationList())
        {
            try { handler(a, b); }
            catch (Exception ex) { Log.Error("Timer subscriber failed", ex); }
        }
    }

    public string Describe()
    {
        var s = State;
        var w = s.Stopwatch;
        var t = s.Timer;
        string timer = t.Finished ? "finished" : t.Running ? "running" : t.IsIdle ? "set" : "paused";
        return $"timer: mode {s.Mode} (shown {s.Shown}); stopwatch {(w.Running ? "running" : "stopped")} {TimeText.ElapsedTenths(w.Elapsed)}, {w.Laps.Count} laps; " +
               $"timer {timer} {TimeText.Remaining(t.Remaining)} of {TimeText.Length(t.Length)}";
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _tick.Dispose();
        }
    }
}
