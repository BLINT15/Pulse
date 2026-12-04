using Pulse.Core.Settings;

namespace Pulse.Core.Timers;

/// <summary>The timer now. <see cref="Finished"/>: it ran out and waits for a click (start again or reset).</summary>
public sealed record TimerState(bool Running, bool Finished, TimeSpan Remaining, TimeSpan Length)
{
    /// <summary>Set but not started (or back at its full length after a reset).</summary>
    public bool IsIdle => !Running && !Finished && Remaining == Length;

    /// <summary>0 at the start, 1 at the end.</summary>
    public double Progress => Length <= TimeSpan.Zero ? 0 : Math.Clamp(1 - Remaining / Length, 0, 1);
}

/// <summary>
/// A kitchen timer: a length, start, pause, go on, a minute more, back to the full length. Pure
/// logic on an injected monotonic clock; not thread-safe (see <see cref="TimerService"/>).
/// </summary>
public sealed class TimerClock
{
    public static readonly TimeSpan MaxLength = TimeSpan.FromSeconds(TimerSettings.MaxSeconds);

    private readonly Func<TimeSpan> _clock;
    private TimeSpan _length;
    private TimeSpan _remaining; // while not running
    private TimeSpan _endsAt;    // while running (clock time)
    private bool _running;
    private bool _finished;

    public TimerClock(Func<TimeSpan> clock, TimeSpan length)
    {
        _clock = clock;
        _length = _remaining = Clamp(length);
    }

    public bool Running => _running;

    public TimerState State => new(_running, _finished, _running ? Max(TimeSpan.Zero, _endsAt - _clock()) : _remaining, _length);

    /// <summary>When it runs out (clock time); null when it does not run.</summary>
    public TimeSpan? EndsAt => _running ? _endsAt : null;

    /// <summary>A new length; the timer stops and waits at it.</summary>
    public void Set(TimeSpan length)
    {
        _length = _remaining = Clamp(length);
        _running = false;
        _finished = false;
    }

    /// <summary>Paused: go on. Set or finished: run the full length.</summary>
    public void Start()
    {
        if (_running) return;
        if (_finished || _remaining <= TimeSpan.Zero) _remaining = _length;
        _finished = false;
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

    /// <summary>Back to the full length, stopped.</summary>
    public void Reset()
    {
        _remaining = _length;
        _running = false;
        _finished = false;
    }

    /// <summary>
    /// More time ("+1 perc"): added to the length and to what is left. A finished timer runs again
    /// for just that long (a snooze).
    /// </summary>
    public void Add(TimeSpan more)
    {
        if (more <= TimeSpan.Zero) return;
        if (_finished)
        {
            Set(more);
            Start();
            return;
        }
        more = Min(more, MaxLength - _length);
        _length += more;
        if (_running) _endsAt += more;
        else _remaining += more;
    }

    /// <summary>Call at <see cref="EndsAt"/>: true when the timer has just run out.</summary>
    public bool Tick()
    {
        if (!_running || _clock() < _endsAt) return false;
        _running = false;
        _finished = true;
        _remaining = TimeSpan.Zero;
        return true;
    }

    private static TimeSpan Clamp(TimeSpan length) =>
        length <= TimeSpan.Zero ? TimeSpan.FromSeconds(TimerSettings.DefaultSeconds) : Min(length, MaxLength);

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
}
