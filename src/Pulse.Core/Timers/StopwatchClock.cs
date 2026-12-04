namespace Pulse.Core.Timers;

/// <summary>The stopwatch now. <see cref="Laps"/> are the total times at each lap press, oldest first.</summary>
public sealed record StopwatchState(bool Running, TimeSpan Elapsed, IReadOnlyList<TimeSpan> Laps)
{
    /// <summary>Stopped at zero: nothing to show but 00:00.</summary>
    public bool IsIdle => !Running && Elapsed == TimeSpan.Zero;

    /// <summary>The length of lap <paramref name="index"/> (the time since the previous press).</summary>
    public TimeSpan LapLength(int index) => Laps[index] - (index > 0 ? Laps[index - 1] : TimeSpan.Zero);
}

/// <summary>
/// A stopwatch: start, pause, go on, laps, back to zero. Pure logic on an injected monotonic
/// clock, so it can be tested without waiting; not thread-safe (see <see cref="TimerService"/>).
/// </summary>
public sealed class StopwatchClock(Func<TimeSpan> clock)
{
    /// <summary>More laps than this are not recorded (the panel shows the last few anyway).</summary>
    public const int MaxLaps = 99;

    private readonly List<TimeSpan> _laps = [];
    private TimeSpan _elapsed;   // while stopped
    private TimeSpan _startedAt; // while running: clock time of the start, less the time before it
    private bool _running;

    public bool Running => _running;

    public TimeSpan Elapsed => _running ? clock() - _startedAt : _elapsed;

    public StopwatchState State => new(_running, Elapsed, _laps.ToArray());

    public void Start()
    {
        if (_running) return;
        _startedAt = clock() - _elapsed;
        _running = true;
    }

    public void Pause()
    {
        if (!_running) return;
        _elapsed = clock() - _startedAt;
        _running = false;
    }

    public void Toggle()
    {
        if (_running) Pause();
        else Start();
    }

    /// <summary>Back to zero, laps forgotten; a running stopwatch stops.</summary>
    public void Reset()
    {
        _running = false;
        _elapsed = TimeSpan.Zero;
        _laps.Clear();
    }

    /// <summary>Records a lap (only while running). False: not running, or too many laps.</summary>
    public bool Lap()
    {
        if (!_running || _laps.Count >= MaxLaps) return false;
        _laps.Add(Elapsed);
        return true;
    }
}
