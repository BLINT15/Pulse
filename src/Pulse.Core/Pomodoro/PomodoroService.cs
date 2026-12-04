using System.Diagnostics;
using Pulse.Core.Settings;

namespace Pulse.Core.Pomodoro;

/// <summary>
/// The Pomodoro timer for the whole app (any thread may call it). While a phase runs, a timer
/// fires once per displayed second, so the widgets redraw only when the countdown changes; when
/// nothing runs it costs nothing. <see cref="Changed"/> and <see cref="PhaseEnded"/> are raised
/// on the caller's or the timer's thread: subscribers post to their own thread without blocking.
/// </summary>
public sealed class PomodoroService : IDisposable
{
    private readonly object _lock = new();
    private readonly PomodoroTimer _timer;
    private readonly Timer _tick;
    private readonly long _origin = Stopwatch.GetTimestamp();
    private bool _disposed;

    public PomodoroService(PomodoroSettings settings)
    {
        _timer = new PomodoroTimer(settings, () => Stopwatch.GetElapsedTime(_origin), () => DateOnly.FromDateTime(DateTime.Now));
        _tick = new Timer(_ => OnTick());
    }

    public event Action<PomodoroState>? Changed;

    /// <summary>A phase ended by itself (not skipped): time for a notification.</summary>
    public event Action<PomodoroTransition>? PhaseEnded;

    public PomodoroState State
    {
        get { lock (_lock) return _timer.State; }
    }

    public void Configure(PomodoroSettings settings) => Do(t => t.Configure(settings));

    public void Toggle() => Do(t => t.Toggle());

    public void Start() => Do(t => t.Start());

    public void Pause() => Do(t => t.Pause());

    public void Skip() => Do(t => t.Skip());

    public void Reset() => Do(t => t.Reset());

    private void Do(Action<PomodoroTimer> action)
    {
        PomodoroState state;
        lock (_lock)
        {
            if (_disposed) return;
            action(_timer);
            state = _timer.State;
            Schedule(state);
        }
        Raise(state, null);
    }

    private void OnTick()
    {
        PomodoroState state;
        PomodoroTransition? transition;
        lock (_lock)
        {
            if (_disposed) return;
            transition = _timer.Tick();
            state = _timer.State;
            Schedule(state);
        }
        if (transition is { Completed: true })
            Log.Info($"Pomodoro: {transition.Ended} ended, {transition.Next} {(transition.NextRunning ? "started" : "waits for a click")}; {state.CompletedToday} focus periods today");
        Raise(state, transition);
    }

    /// <summary>Next tick: when the displayed second changes (a few ms late, so it has changed).</summary>
    private void Schedule(PomodoroState state)
    {
        if (!state.Running)
        {
            _tick.Change(Timeout.Infinite, Timeout.Infinite);
            return;
        }
        var fraction = state.Remaining - TimeSpan.FromSeconds(Math.Floor(state.Remaining.TotalSeconds));
        var due = fraction + TimeSpan.FromMilliseconds(15);
        if (state.Remaining < TimeSpan.FromSeconds(1)) due = state.Remaining + TimeSpan.FromMilliseconds(15);
        _tick.Change(due, Timeout.InfiniteTimeSpan);
    }

    private void Raise(PomodoroState state, PomodoroTransition? transition)
    {
        if (transition is { Completed: true }) Invoke(PhaseEnded, transition);
        Invoke(Changed, state);
    }

    private static void Invoke<T>(Action<T>? handlers, T arg)
    {
        if (handlers is null) return;
        foreach (Action<T> handler in handlers.GetInvocationList())
        {
            try { handler(arg); }
            catch (Exception ex) { Log.Error("Pomodoro subscriber failed", ex); }
        }
    }

    public string Describe()
    {
        var s = State;
        return $"pomodoro: {s.Phase} {(s.Running ? "running" : "paused")} {s.Clock} of {s.Length.TotalMinutes:0} min, " +
               $"{s.CompletedToday} done today, {s.FocusInCycle}/{s.LongBreakEvery} in this cycle";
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
