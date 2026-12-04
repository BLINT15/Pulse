using System.Text.Json.Serialization;

namespace Pulse.Core.Settings;

public enum WidgetSide { Left, Right }

/// <summary>The largest size a widget may take; it still shrinks further when space runs out.</summary>
public enum WidgetSize { Full, Compact, Icon }

public enum AccentSource { Cover, Windows }

/// <summary>Light or dark panels and settings window; "System" follows the Windows app mode.</summary>
public enum ThemeChoice { System, Light, Dark }

/// <summary>The color of the load bars and graphs (high loads still turn yellow, then red).</summary>
public enum AccentChoice { Pulse, Windows }

/// <summary>The taskbar widgets' ids, as the settings and the taskbar layout know them.</summary>
public static class WidgetIds
{
    public const string System = "system";
    public const string Media = "media";
    public const string Audio = "audio";

    public static IReadOnlyList<string> All { get; } = [System, Media, Audio];
}

/// <summary>One taskbar widget: shown or not, on which side of the taskbar icons, and how big at most.</summary>
public sealed record WidgetSettings
{
    public bool Enabled { get; init; } = true;
    public WidgetSide Side { get; init; } = WidgetSide.Right;
    public WidgetSize MaxSize { get; init; } = WidgetSize.Full;
}

/// <summary>One monitor's taskbar: widgets at all, and which of the enabled widgets it leaves out.</summary>
public sealed record MonitorSettings
{
    public static MonitorSettings Default { get; } = new();

    public bool Enabled { get; init; } = true;

    /// <summary>Widget ids (<see cref="WidgetIds"/>) not shown on this monitor.</summary>
    public string[] HiddenWidgets { get; init; } = [];

    [JsonIgnore]
    public bool IsDefault => Enabled && HiddenWidgets.Length == 0;

    public bool Shows(string widgetId) => Enabled && !HiddenWidgets.Contains(widgetId, StringComparer.OrdinalIgnoreCase);

    public bool SameAs(MonitorSettings other) =>
        Enabled == other.Enabled && HiddenWidgets.SequenceEqual(other.HiddenWidgets, StringComparer.OrdinalIgnoreCase);
}

public sealed record LockKeySettings
{
    public bool Enabled { get; init; } = true;
    public bool CapsLock { get; init; } = true;
    public bool NumLock { get; init; } = true;
    public bool ScrollLock { get; init; } = true;
    public bool Insert { get; init; } = true;
    public int DurationMs { get; init; } = 2000;
}

public sealed record AudioSettings
{
    /// <summary>Global hotkey that toggles the default microphone's mute ("" = none). Not Ctrl+Alt+M:
    /// on the Hungarian layout that is AltGr+M, which types "&lt;".</summary>
    public string MicMuteHotkey { get; init; } = "Ctrl+Alt+Shift+M";

    /// <summary>Show the on-screen indicator when the microphone is muted or unmuted.</summary>
    public bool MicMuteIndicator { get; init; } = true;

    /// <summary>Also make the chosen output the default communications device (calls).</summary>
    public bool SwitchCommunications { get; init; } = true;

    /// <summary>Output device ids left out of the switcher.</summary>
    public string[] HiddenOutputs { get; init; } = [];
}

/// <summary>
/// Everything the user can change. Immutable: changes go through <see cref="SettingsStore.Update"/>.
/// Missing properties in the JSON keep their defaults, so new settings need no migration.
/// </summary>
public sealed record PulseSettings
{
    /// <summary>2: per-monitor settings (<see cref="Monitors"/>) replaced the list of monitors without widgets.</summary>
    public const int CurrentVersion = 2;

    public int Version { get; init; } = CurrentVersion;

    public WidgetSettings SystemWidget { get; init; } = new() { Side = WidgetSide.Right };
    public WidgetSettings MediaWidget { get; init; } = new() { Side = WidgetSide.Left };
    public WidgetSettings AudioWidget { get; init; } = new() { Side = WidgetSide.Right };

    /// <summary>
    /// Per monitor, by device name (DISPLAY2): widgets at all, and which ones. Monitors not listed
    /// show every enabled widget. Device names can change when monitors are reconnected.
    /// </summary>
    public IReadOnlyDictionary<string, MonitorSettings> Monitors { get; init; } =
        new Dictionary<string, MonitorSettings>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Version 1's monitors without widgets: only read, and moved into <see cref="Monitors"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? DisabledMonitors { get; init; }

    /// <summary>Panels and the settings window. The taskbar widgets always match the taskbar.</summary>
    public ThemeChoice Theme { get; init; } = ThemeChoice.System;

    public AccentChoice Accent { get; init; } = AccentChoice.Pulse;

    public bool Visualizer { get; init; } = true;
    public AccentSource VisualizerColor { get; init; } = AccentSource.Cover;

    /// <summary>Sensor sampling period: 1, 2 or 5 seconds.</summary>
    public int SensorIntervalSeconds { get; init; } = 1;

    /// <summary>
    /// While a full-screen app (a game) is in front: sample at most every 5 s and watch the
    /// taskbars less often. The visualizer pauses there regardless.
    /// </summary>
    public bool QuietInFullscreen { get; init; } = true;

    /// <summary>"utility" (Task Manager's number) or "time".</summary>
    public string CpuMetric { get; init; } = "utility";

    public LockKeySettings LockKeys { get; init; } = new();

    public AudioSettings Audio { get; init; } = new();

    public static PulseSettings Default { get; } = new();

    public MonitorSettings Monitor(string monitorName) =>
        Monitors.TryGetValue(monitorName, out var m) ? m : MonitorSettings.Default;

    /// <summary>Returns a copy with one monitor's settings changed (default settings are not stored).</summary>
    public PulseSettings WithMonitor(string monitorName, Func<MonitorSettings, MonitorSettings> change)
    {
        var monitors = new Dictionary<string, MonitorSettings>(Monitors, StringComparer.OrdinalIgnoreCase);
        monitors[monitorName] = change(Monitor(monitorName));
        return this with { Monitors = NormalizeMonitors(monitors, null) };
    }

    public WidgetSettings Widget(string widgetId) => widgetId switch
    {
        WidgetIds.System => SystemWidget,
        WidgetIds.Media => MediaWidget,
        WidgetIds.Audio => AudioWidget,
        _ => throw new ArgumentOutOfRangeException(nameof(widgetId), widgetId, "unknown widget"),
    };

    /// <summary>Clamp values a hand-edited file could get wrong.</summary>
    public PulseSettings Normalized() => this with
    {
        Version = CurrentVersion,
        SensorIntervalSeconds = SensorIntervalSeconds switch { <= 1 => 1, <= 2 => 2, _ => 5 },
        CpuMetric = CpuMetric is "time" ? "time" : "utility",
        Monitors = NormalizeMonitors(Monitors, DisabledMonitors),
        DisabledMonitors = null,
        LockKeys = (LockKeys ?? new()) with { DurationMs = Math.Clamp(LockKeys?.DurationMs ?? 2000, 500, 10000) },
        Audio = (Audio ?? new()) with
        {
            MicMuteHotkey = Audio?.MicMuteHotkey ?? "",
            HiddenOutputs = Audio?.HiddenOutputs ?? [],
        },
        SystemWidget = NormalizeWidget(SystemWidget, WidgetSide.Right),
        MediaWidget = NormalizeWidget(MediaWidget, WidgetSide.Left),
        AudioWidget = NormalizeWidget(AudioWidget, WidgetSide.Right),
    };

    /// <summary>True when the taskbar widgets have to be rebuilt to reflect the change.</summary>
    public bool AffectsTaskbar(PulseSettings other) =>
        SystemWidget != other.SystemWidget ||
        MediaWidget != other.MediaWidget ||
        AudioWidget != other.AudioWidget ||
        !SameMonitors(Monitors, other.Monitors) ||
        Visualizer != other.Visualizer ||
        VisualizerColor != other.VisualizerColor ||
        Accent != other.Accent;

    private static WidgetSettings NormalizeWidget(WidgetSettings? widget, WidgetSide defaultSide) =>
        widget is null ? new() { Side = defaultSide }
        : Enum.IsDefined(widget.MaxSize) ? widget : widget with { MaxSize = WidgetSize.Full };

    private static bool SameMonitors(IReadOnlyDictionary<string, MonitorSettings> a, IReadOnlyDictionary<string, MonitorSettings> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var other) && kv.Value.SameAs(other));

    /// <summary>
    /// Case-insensitive keys, known widget ids only (sorted, once each), version 1's disabled
    /// monitors folded in, and no entries that only repeat the defaults.
    /// </summary>
    private static IReadOnlyDictionary<string, MonitorSettings> NormalizeMonitors(
        IReadOnlyDictionary<string, MonitorSettings>? monitors, string[]? legacyDisabled)
    {
        var result = new Dictionary<string, MonitorSettings>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, settings) in monitors ?? new Dictionary<string, MonitorSettings>())
        {
            if (string.IsNullOrWhiteSpace(name) || settings is null) continue;
            var hidden = (settings.HiddenWidgets ?? [])
                .Where(id => id is not null && WidgetIds.All.Contains(id, StringComparer.OrdinalIgnoreCase))
                .Select(id => id.ToLowerInvariant())
                .Distinct()
                .Order(StringComparer.Ordinal)
                .ToArray();
            result[name.Trim()] = settings with { HiddenWidgets = hidden };
        }
        foreach (var name in legacyDisabled ?? [])
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            var key = name.Trim();
            result[key] = (result.TryGetValue(key, out var m) ? m : MonitorSettings.Default) with { Enabled = false };
        }
        foreach (var key in result.Where(kv => kv.Value.IsDefault).Select(kv => kv.Key).ToList()) result.Remove(key);
        return result;
    }
}
