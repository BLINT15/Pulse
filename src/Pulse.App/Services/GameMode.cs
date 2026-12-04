using System.Diagnostics;
using Pulse.Core;

namespace Pulse.App.Services;

/// <summary>
/// Notices a full-screen app in front (a game, a presentation, a full-screen video) by polling
/// the shell's notification state every 2 s, and says when that starts and ends. Pulse then
/// samples and watches the taskbars less often, so the game gets the CPU.
/// </summary>
internal sealed class GameMode : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    private readonly Timer _timer;
    private readonly object _gate = new();
    private bool? _forced;
    private bool _detected;
    private long _since = Stopwatch.GetTimestamp();
    private int _activations;

    public GameMode()
    {
        _timer = new Timer(_ => Poll(), null, TimeSpan.Zero, PollInterval);
    }

    /// <summary>True while a full-screen app is in front (or forced on for a test).</summary>
    public bool Active { get; private set; }

    /// <summary>Raised on a thread-pool thread when <see cref="Active"/> changes.</summary>
    public event Action<bool>? Changed;

    /// <summary>Test hook: true/false forces the state, null goes back to detection.</summary>
    public void Force(bool? active)
    {
        lock (_gate) _forced = active;
        Poll();
    }

    public string Describe()
    {
        lock (_gate)
        {
            string source = _forced is null ? "detected" : "forced";
            return $"game mode: {(Active ? "ON" : "off")} ({source}) for {Duration(Stopwatch.GetElapsedTime(_since))}, " +
                   $"full-screen app in front now: {_detected}, activations: {_activations}";
        }
    }

    private void Poll()
    {
        bool changed, now;
        lock (_gate)
        {
            try { _detected = FullscreenState.AppInFront(); }
            catch (Exception ex) { Log.Warn($"Game mode: detection failed: {ex.Message}"); }
            now = _forced ?? _detected;
            changed = now != Active;
            if (changed)
            {
                var lasted = Stopwatch.GetElapsedTime(_since);
                Active = now;
                _since = Stopwatch.GetTimestamp();
                if (now) _activations++;
                Log.Info(now
                    ? (_forced is null ? "Game mode on: a full-screen app is in front" : "Game mode on (forced by the control pipe)")
                    : $"Game mode off after {Duration(lasted)}");
            }
        }
        if (!changed) return;
        try { Changed?.Invoke(now); }
        catch (Exception ex) { Log.Error("Game mode change handler failed", ex); }
    }

    private static string Duration(TimeSpan t) =>
        t.TotalMinutes < 2 ? $"{t.TotalSeconds:0} s" : t.TotalHours < 2 ? $"{t.TotalMinutes:0} min" : $"{t.TotalHours:0.0} h";

    public void Dispose() => _timer.Dispose();
}
