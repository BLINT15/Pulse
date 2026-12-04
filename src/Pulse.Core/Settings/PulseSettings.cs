namespace Pulse.Core.Settings;

public enum WidgetSide { Left, Right }

public enum AccentSource { Cover, Windows }

/// <summary>One taskbar widget: shown or not, and on which side of the taskbar icons.</summary>
public sealed record WidgetSettings
{
    public bool Enabled { get; init; } = true;
    public WidgetSide Side { get; init; } = WidgetSide.Right;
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
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    public WidgetSettings SystemWidget { get; init; } = new() { Side = WidgetSide.Right };
    public WidgetSettings MediaWidget { get; init; } = new() { Side = WidgetSide.Left };
    public WidgetSettings AudioWidget { get; init; } = new() { Side = WidgetSide.Right };

    /// <summary>Monitors (device names such as DISPLAY2) that get no widgets.</summary>
    public string[] DisabledMonitors { get; init; } = [];

    public bool Visualizer { get; init; } = true;
    public AccentSource VisualizerColor { get; init; } = AccentSource.Cover;

    /// <summary>Sensor sampling period: 1, 2 or 5 seconds.</summary>
    public int SensorIntervalSeconds { get; init; } = 1;

    /// <summary>"utility" (Task Manager's number) or "time".</summary>
    public string CpuMetric { get; init; } = "utility";

    public LockKeySettings LockKeys { get; init; } = new();

    public AudioSettings Audio { get; init; } = new();

    public static PulseSettings Default { get; } = new();

    /// <summary>Clamp values a hand-edited file could get wrong.</summary>
    public PulseSettings Normalized() => this with
    {
        Version = CurrentVersion,
        SensorIntervalSeconds = SensorIntervalSeconds switch { <= 1 => 1, <= 2 => 2, _ => 5 },
        CpuMetric = CpuMetric is "time" ? "time" : "utility",
        DisabledMonitors = DisabledMonitors ?? [],
        LockKeys = (LockKeys ?? new()) with { DurationMs = Math.Clamp(LockKeys?.DurationMs ?? 2000, 500, 10000) },
        Audio = (Audio ?? new()) with
        {
            MicMuteHotkey = Audio?.MicMuteHotkey ?? "",
            HiddenOutputs = Audio?.HiddenOutputs ?? [],
        },
        SystemWidget = SystemWidget ?? new() { Side = WidgetSide.Right },
        MediaWidget = MediaWidget ?? new() { Side = WidgetSide.Left },
        AudioWidget = AudioWidget ?? new() { Side = WidgetSide.Right },
    };

    /// <summary>True when the taskbar widgets have to be rebuilt to reflect the change.</summary>
    public bool AffectsTaskbar(PulseSettings other) =>
        SystemWidget != other.SystemWidget ||
        MediaWidget != other.MediaWidget ||
        AudioWidget != other.AudioWidget ||
        !DisabledMonitors.SequenceEqual(other.DisabledMonitors, StringComparer.OrdinalIgnoreCase) ||
        Visualizer != other.Visualizer ||
        VisualizerColor != other.VisualizerColor;
}
