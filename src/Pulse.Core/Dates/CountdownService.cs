using Pulse.Core.Settings;

namespace Pulse.Core.Dates;

/// <summary>The dates now: the settings, every event (upcoming first), and the one on the taskbar.</summary>
public sealed record CountdownSnapshot(CountdownSettings Settings, IReadOnlyList<CountdownItem> Items, CountdownItem? Shown);

/// <summary>
/// The date countdown for the whole app (any thread may call it). A timer fires when the taskbar's
/// text changes (every second, minute or day, depending on the format, but at least once a minute)
/// and when a date is reached. Dates are raised on the caller's or the timer's thread:
/// subscribers post to their own thread without blocking.
/// </summary>
public sealed class CountdownService : IDisposable
{
    /// <summary>A date reached while the computer slept still gets its notification, if it was this recent.</summary>
    public static readonly TimeSpan NotifyWithin = TimeSpan.FromHours(12);

    private static readonly TimeSpan Late = TimeSpan.FromMilliseconds(15);

    private readonly object _lock = new();
    private readonly Func<DateTime> _utcNow;
    private readonly TimeZoneInfo _zone;
    private readonly Timer _tick;
    private CountdownSettings _settings;
    private DateTime _checkedUtc;
    private bool _disposed;

    public CountdownService(CountdownSettings settings, Func<DateTime>? utcNow = null, TimeZoneInfo? zone = null)
    {
        _settings = settings;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _zone = zone ?? TimeZoneInfo.Local;
        _checkedUtc = _utcNow();
        _tick = new Timer(_ => Update());
        Update();
    }

    public event Action<CountdownSnapshot>? Changed;

    /// <summary>A date was reached (the item's date is the one just reached).</summary>
    public event Action<CountdownItem>? Reached;

    public CountdownSnapshot State
    {
        get { lock (_lock) return Snapshot(_utcNow()); }
    }

    public void Configure(CountdownSettings settings)
    {
        lock (_lock) _settings = settings;
        Update();
    }

    /// <summary>Raises <see cref="Changed"/>, the notifications due, and plans the next tick.</summary>
    private void Update()
    {
        CountdownSnapshot state;
        IReadOnlyList<CountdownItem> reached;
        lock (_lock)
        {
            if (_disposed) return;
            var now = _utcNow();
            // After a long sleep only the recent dates are worth a notification; a clock set back starts over.
            var from = now - _checkedUtc > NotifyWithin ? now - NotifyWithin : _checkedUtc;
            reached = now > from ? CountdownMath.Reached(_settings.Dates, from, now, _zone) : [];
            _checkedUtc = now;
            state = Snapshot(now);
            Schedule(state);
        }
        foreach (var item in reached)
        {
            Log.Info($"Countdown: {(item.Event.Name.Length > 0 ? item.Event.Name : "(no name)")} reached ({item.Target:yyyy-MM-dd HH:mm})");
            Invoke(Reached, item);
        }
        Invoke(Changed, state);
    }

    private CountdownSnapshot Snapshot(DateTime nowUtc)
    {
        var items = CountdownMath.Items(_settings.Dates, nowUtc, _zone);
        return new CountdownSnapshot(_settings, items, CountdownMath.Shown(items, _settings.Shown));
    }

    /// <summary>Next tick: the taskbar's text changes, or the next date comes, whichever is sooner.</summary>
    private void Schedule(CountdownSnapshot state)
    {
        if (state.Shown is not { } shown)
        {
            _tick.Change(Timeout.Infinite, Timeout.Infinite);
            return;
        }
        var due = CountdownText.UntilChange(shown.Remaining, state.Settings.Format);
        if (state.Items.FirstOrDefault(i => !i.Passed) is { } next && next.Remaining < due) due = next.Remaining;
        _tick.Change(due + Late, Timeout.InfiniteTimeSpan);
    }

    private static void Invoke<T>(Action<T>? handlers, T arg)
    {
        if (handlers is null) return;
        foreach (Action<T> handler in handlers.GetInvocationList())
        {
            try { handler(arg); }
            catch (Exception ex) { Log.Error("Countdown subscriber failed", ex); }
        }
    }

    public string Describe()
    {
        var s = State;
        if (s.Items.Count == 0) return "countdown: no dates";
        var lines = s.Items.Select(i =>
            $"{(ReferenceEquals(i, s.Shown) ? "* " : "  ")}{CountdownText.Label(i)}: {i.Target:yyyy-MM-dd HH:mm}{(i.Event.Yearly ? " yearly" : "")}, " +
            $"{(i.Passed ? "passed " : "")}{CountdownText.Long(i.Remaining, s.Settings.Format)}");
        return $"countdown: {s.Items.Count} dates, format {s.Settings.Format}, shown {(s.Settings.Shown is null ? "nearest" : "chosen")}\n" + string.Join('\n', lines);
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
