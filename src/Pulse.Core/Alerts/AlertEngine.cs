using Pulse.Core.Settings;

namespace Pulse.Core.Alerts;

public enum AlertKind { GpuTemperature, Memory, GpuMemory }

/// <summary>An alert that just fired: the value now, the threshold, and how long it has been above.</summary>
public sealed record AlertEvent(AlertKind Kind, double Value, double Threshold, TimeSpan Above);

/// <summary>
/// Decides when a value has been too high for long enough to say so. A value must stay at or
/// above its threshold for <see cref="SustainFor"/> (a short spike is not worth a notification),
/// then the alert fires once. It fires again only after the value fell back below the threshold
/// minus a margin (<see cref="Hysteresis"/>), and not within <see cref="Cooldown"/> of the last one.
/// Not thread-safe: one thread (the sensor thread) calls it.
/// </summary>
public sealed class AlertEngine
{
    public static readonly TimeSpan SustainFor = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(10);

    private readonly RuleState[] _states = Enum.GetValues<AlertKind>().Select(_ => new RuleState()).ToArray();

    /// <summary>Degrees or percentage points below the threshold that re-arm an alert.</summary>
    public static double Hysteresis(AlertKind kind) => 5;

    public static AlertRule RuleOf(AlertSettings settings, AlertKind kind) => kind switch
    {
        AlertKind.GpuTemperature => settings.GpuTemperature,
        AlertKind.Memory => settings.Memory,
        AlertKind.GpuMemory => settings.GpuMemory,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>True while the alert has fired and the value has not come back down yet.</summary>
    public bool IsActive(AlertKind kind) => _states[(int)kind].Fired;

    /// <param name="value">The current value; null when the sensor has nothing (it then counts as "not above").</param>
    /// <param name="now">Monotonic time (e.g. since start).</param>
    /// <returns>The alert, when it fires now.</returns>
    public AlertEvent? Evaluate(AlertSettings settings, AlertKind kind, double? value, TimeSpan now)
    {
        var state = _states[(int)kind];
        var rule = RuleOf(settings, kind);
        if (!settings.Enabled || !rule.Enabled)
        {
            state.AboveSince = null;
            state.Fired = false;
            return null;
        }
        if (value is not { } v || !double.IsFinite(v))
        {
            state.AboveSince = null;
            return null;
        }

        if (v >= rule.Threshold)
        {
            state.AboveSince ??= now;
            var above = now - state.AboveSince.Value;
            bool cooled = state.LastFiredAt is not { } last || now - last >= Cooldown;
            if (!state.Fired && above >= SustainFor && cooled)
            {
                state.Fired = true;
                state.LastFiredAt = now;
                return new AlertEvent(kind, v, rule.Threshold, above);
            }
            return null;
        }

        state.AboveSince = null;
        if (state.Fired && v < rule.Threshold - Hysteresis(kind)) state.Fired = false;
        return null;
    }

    /// <summary>One line per rule, for the control pipe.</summary>
    public string Describe(AlertSettings settings, TimeSpan now) => string.Join(Environment.NewLine,
        Enum.GetValues<AlertKind>().Select(kind =>
        {
            var rule = RuleOf(settings, kind);
            var s = _states[(int)kind];
            string state = !settings.Enabled || !rule.Enabled ? "off"
                : s.Fired ? "fired"
                : s.AboveSince is { } since ? $"above for {(now - since).TotalSeconds:0} s"
                : "ok";
            string last = s.LastFiredAt is { } at ? $", last {(now - at).TotalMinutes:0.0} min ago" : "";
            return $"{kind}: threshold {rule.Threshold:0}, {state}{last}";
        }));

    private sealed class RuleState
    {
        public TimeSpan? AboveSince;
        public bool Fired;
        public TimeSpan? LastFiredAt;
    }
}
