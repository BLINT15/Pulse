using System.Text.Json.Serialization;
using Pulse.Core.Tools.YouTube;

namespace Pulse.Core.Settings;

/// <summary>Left: at the left end of the taskbar; Right: next to the tray; BesideStart: just left of the Start button.</summary>
public enum WidgetSide { Left, Right, BesideStart }

/// <summary>The largest size a widget may take; it still shrinks further when space runs out.</summary>
public enum WidgetSize { Full, Compact, Icon }

public enum AccentSource { Cover, Windows }

/// <summary>Light or dark panels and settings window; "System" follows the Windows app mode.</summary>
public enum ThemeChoice { System, Light, Dark }

/// <summary>The color of the load bars and graphs (high loads still turn yellow, then red).</summary>
public enum AccentChoice { Pulse, Windows }

/// <summary>
/// How icon-only widgets look (a widget narrowed to its icon, and the clipboard, which is always
/// one): <see cref="Default"/> keeps each widget's own look; the others give every one the same
/// button shape: a rounded tile, a circle, a thin outline, or a tile tinted with the accent color.
/// </summary>
public enum IconStyle { Default, Tile, Circle, Outline, Accent }

/// <summary>The taskbar widgets' ids, as the settings and the taskbar layout know them.</summary>
public static class WidgetIds
{
    public const string System = "system";
    public const string Media = "media";
    public const string Audio = "audio";
    public const string Pomodoro = "pomodoro";
    public const string Clipboard = "clipboard";
    public const string Tools = "tools";
    public const string Timer = "timer";
    public const string Countdown = "countdown";
    public const string Mouse = "mouse";
    public const string Headset = "headset";
    public const string Home = "home";

    public static IReadOnlyList<string> All { get; } = [System, Media, Audio, Pomodoro, Timer, Countdown, Clipboard, Tools, Mouse, Headset, Home];

    /// <summary>
    /// The order of the widgets before anyone changes it, left to right within each side. It matches
    /// the layout of the versions before the order could be set: media then Pomodoro on the left,
    /// the toolbar then the clipboard beside Start, audio, system, clipboard on the right. The stopwatch
    /// and the countdown came later: on the left, after the Pomodoro (an older list gets them at its end).
    /// The mouse and the headset battery came next: at the right end, next to the corner of the taskbar.
    /// The home widget is the newest: on the right, before the audio widget (an older list gets it at its end).
    /// </summary>
    public static IReadOnlyList<string> DefaultOrder { get; } = [Media, Pomodoro, Timer, Countdown, Tools, Home, Audio, System, Clipboard, Mouse, Headset];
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

/// <summary>One alert: on or off, and the value (degrees or percent) it watches for.</summary>
public sealed record AlertRule
{
    public bool Enabled { get; init; } = true;
    public double Threshold { get; init; }
}

/// <summary>Notifications when a value stays above its threshold (see Pulse.Core.Alerts).</summary>
public sealed record AlertSettings
{
    public const double DefaultGpuTemperature = 85, DefaultMemory = 90, DefaultGpuMemory = 95;

    public bool Enabled { get; init; } = true;
    public AlertRule GpuTemperature { get; init; } = new() { Threshold = DefaultGpuTemperature };
    public AlertRule Memory { get; init; } = new() { Threshold = DefaultMemory };
    public AlertRule GpuMemory { get; init; } = new() { Threshold = DefaultGpuMemory };

    /// <summary>Missing rules and thresholds take the defaults; the rest is kept in a sane range.</summary>
    public AlertSettings Normalized() => this with
    {
        GpuTemperature = Rule(GpuTemperature, DefaultGpuTemperature, 50, 110),
        Memory = Rule(Memory, DefaultMemory, 50, 99),
        GpuMemory = Rule(GpuMemory, DefaultGpuMemory, 50, 99),
    };

    private static AlertRule Rule(AlertRule? rule, double fallback, double min, double max) =>
        rule is null ? new() { Threshold = fallback }
        : rule with { Threshold = rule.Threshold > 0 && double.IsFinite(rule.Threshold) ? Math.Clamp(rule.Threshold, min, max) : fallback };
}

/// <summary>The Pomodoro timer's phases, in minutes.</summary>
public sealed record PomodoroSettings
{
    public int FocusMinutes { get; init; } = 25;
    public int ShortBreakMinutes { get; init; } = 5;
    public int LongBreakMinutes { get; init; } = 15;

    /// <summary>A long break after this many focus periods.</summary>
    public int LongBreakEvery { get; init; } = 4;

    /// <summary>A break starts by itself when a focus period ends.</summary>
    public bool AutoStartBreaks { get; init; } = true;

    /// <summary>The next focus period starts by itself when a break ends (off: it waits for a click).</summary>
    public bool AutoStartFocus { get; init; }

    /// <summary>The notification at the end of a phase makes a sound.</summary>
    public bool Sound { get; init; } = true;

    public PomodoroSettings Normalized() => this with
    {
        FocusMinutes = Math.Clamp(FocusMinutes <= 0 ? 25 : FocusMinutes, 1, 180),
        ShortBreakMinutes = Math.Clamp(ShortBreakMinutes <= 0 ? 5 : ShortBreakMinutes, 1, 60),
        LongBreakMinutes = Math.Clamp(LongBreakMinutes <= 0 ? 15 : LongBreakMinutes, 1, 120),
        LongBreakEvery = Math.Clamp(LongBreakEvery <= 0 ? 4 : LongBreakEvery, 2, 12),
    };
}

/// <summary>What the stopwatch widget shows: the stopwatch (counts up) or the timer (counts down).</summary>
public enum TimerMode { Stopwatch, Timer }

/// <summary>The stopwatch and timer: the one the widget shows, the timer's length, the sound at its end.</summary>
public sealed record TimerSettings
{
    public const int DefaultSeconds = 5 * 60;
    public const int MaxSeconds = 24 * 3600 - 1;

    public TimerMode Mode { get; init; } = TimerMode.Stopwatch;

    /// <summary>The timer's length, the last one set.</summary>
    public int Seconds { get; init; } = DefaultSeconds;

    /// <summary>The notification at the end of the timer makes a sound.</summary>
    public bool Sound { get; init; } = true;

    public TimerSettings Normalized() => this with
    {
        Mode = Enum.IsDefined(Mode) ? Mode : TimerMode.Stopwatch,
        Seconds = Seconds <= 0 ? DefaultSeconds : Math.Min(Seconds, MaxSeconds),
    };
}

/// <summary>
/// How the date countdown reads on the taskbar: days and h:mm:ss, days hours minutes, or days only.
/// Within the last day every format counts h:mm:ss.
/// </summary>
public enum CountdownFormat { Seconds, Minutes, Days }

/// <summary>One date to count down to.</summary>
public sealed record CountdownDate
{
    /// <summary>Stable key (the taskbar's choice refers to it); made up when missing.</summary>
    public string Id { get; init; } = "";

    /// <summary>Optional; without a name the date stands in for it.</summary>
    public string Name { get; init; } = "";

    /// <summary>Local date and time, to the minute.</summary>
    public DateTime Date { get; init; }

    /// <summary>Comes back every year (a birthday): once reached, it counts to the next year's date.</summary>
    public bool Yearly { get; init; }

    public static string NewId() => Guid.NewGuid().ToString("N")[..8];
}

/// <summary>The date countdown: the dates, the one on the taskbar, its format, the notification.</summary>
public sealed record CountdownSettings
{
    public const int MaxDates = 20;
    public const int MaxNameLength = 40;

    public CountdownDate[] Dates { get; init; } = [];

    /// <summary>Id of the event the taskbar shows; null (or a deleted one): the nearest upcoming.</summary>
    public string? Shown { get; init; }

    public CountdownFormat Format { get; init; } = CountdownFormat.Minutes;

    /// <summary>A notification when a date is reached.</summary>
    public bool Notify { get; init; } = true;

    public bool Sound { get; init; } = true;

    /// <summary>
    /// Entries that have a date, at most <see cref="MaxDates"/>, unique ids, trimmed names, local dates to the
    /// minute; the shown id only if it exists. A list that is fine already is kept as is (same array).
    /// </summary>
    public CountdownSettings Normalized()
    {
        var events = NormalizeDates(Dates);
        string? shown = Shown is not null && events.Any(e => e.Id == Shown) ? Shown : null;
        return this with
        {
            Dates = events,
            Shown = shown,
            Format = Enum.IsDefined(Format) ? Format : CountdownFormat.Minutes,
        };
    }

    private static CountdownDate[] NormalizeDates(CountdownDate[]? events)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<CountdownDate>();
        foreach (var e in events ?? [])
        {
            if (e is null || e.Date == default || result.Count >= MaxDates) continue;
            var d = e.Date.Kind == DateTimeKind.Utc ? e.Date.ToLocalTime() : e.Date;
            if (d.Year < 1800 || d.Year > 9000) continue;
            string id = e.Id?.Trim() ?? "";
            if (id.Length == 0 || !ids.Add(id))
            {
                do id = CountdownDate.NewId(); while (!ids.Add(id));
            }
            string name = (e.Name ?? "").Trim();
            if (name.Length > MaxNameLength) name = name[..MaxNameLength].TrimEnd();
            var date = new DateTime(d.Year, d.Month, d.Day, d.Hour, d.Minute, 0, DateTimeKind.Unspecified);
            result.Add(e.Id == id && e.Name == name && e.Date == date && e.Date.Kind == DateTimeKind.Unspecified
                ? e : e with { Id = id, Name = name, Date = date });
        }
        bool same = events is not null && events.Length == result.Count && events.Zip(result).All(p => ReferenceEquals(p.First, p.Second));
        return same ? events! : [.. result];
    }
}

/// <summary>Frame rate of the app in front (a game), on the system widget and panel.</summary>
public sealed record FpsSettings
{
    public bool Enabled { get; init; } = true;

    /// <summary>Only while a full-screen window (a game) is in front; off: any app that draws frames.</summary>
    public bool OnlyFullscreen { get; init; } = true;
}

/// <summary>Updates of an installed copy from the GitHub releases.</summary>
public sealed record UpdateSettings
{
    /// <summary>Look for a new version every few hours, download it, install it at the next start.</summary>
    public bool Automatic { get; init; } = true;
}

/// <summary>Clipboard history: kept in memory only, and only while its widget is enabled.</summary>
public sealed record ClipboardSettings
{
    public int MaxItems { get; init; } = 25;

    public ClipboardSettings Normalized() => this with { MaxItems = MaxItems switch { <= 10 => 10, <= 25 => 25, _ => 50 } };
}

/// <summary>The YouTube downloader's choices, remembered from the last download.</summary>
public sealed record YouTubeSettings
{
    /// <summary>Where the files go; null: the Downloads folder.</summary>
    public string? Folder { get; init; }

    public DownloadKind Kind { get; init; } = DownloadKind.Video;
    public VideoQuality Quality { get; init; } = VideoQuality.Mp4Best;

    public YouTubeSettings Normalized() => this with
    {
        Folder = string.IsNullOrWhiteSpace(Folder) ? null : Folder.Trim(),
        Kind = Enum.IsDefined(Kind) ? Kind : DownloadKind.Video,
        Quality = Enum.IsDefined(Quality) ? Quality : VideoQuality.Mp4Best,
    };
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
    public WidgetSettings PomodoroWidget { get; init; } = new() { Side = WidgetSide.Left };

    /// <summary>Stopwatch and timer.</summary>
    public WidgetSettings TimerWidget { get; init; } = new() { Side = WidgetSide.Left };

    /// <summary>The date countdown; on the taskbar only once there is a date (see <see cref="ShowsWidget"/>).</summary>
    public WidgetSettings CountdownWidget { get; init; } = new() { Side = WidgetSide.Left };

    /// <summary>Off until the user turns it on: the history keeps whatever is copied (in memory).</summary>
    public WidgetSettings ClipboardWidget { get; init; } = new() { Side = WidgetSide.Right, Enabled = false };

    /// <summary>The toolbar: an icon that opens the small tools (the YouTube downloader, …).</summary>
    public WidgetSettings ToolsWidget { get; init; } = new() { Side = WidgetSide.BesideStart };

    /// <summary>
    /// The wireless mouse's battery (Logitech, HID++). The app puts it on a taskbar only once a
    /// mouse has answered, so without such a mouse nothing shows.
    /// </summary>
    public WidgetSettings MouseWidget { get; init; } = new() { Side = WidgetSide.Right };

    /// <summary>
    /// The wireless headset's battery (Audeze Maxwell, through its USB dongle). Like the mouse,
    /// on a taskbar only once the headset has answered.
    /// </summary>
    public WidgetSettings HeadsetWidget { get; init; } = new() { Side = WidgetSide.Right };

    /// <summary>
    /// The home widget (Home Assistant entities on a panel). On a taskbar only once the panel has an
    /// entity and Home Assistant's address is set (see <see cref="ShowsWidget"/>).
    /// </summary>
    public WidgetSettings HomeWidget { get; init; } = new() { Side = WidgetSide.Right };

    public YouTubeSettings YouTube { get; init; } = new();

    public UpdateSettings Updates { get; init; } = new();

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

    /// <summary>Previous, play / pause and next on the media widget; off: the widget is narrower (the panel keeps them).</summary>
    public bool MediaButtons { get; init; } = true;

    /// <summary>
    /// Widget ids (<see cref="WidgetIds"/>), left to right on a horizontal taskbar (top to bottom on a
    /// vertical one). Only the order within a side counts: each side takes its widgets in this order.
    /// </summary>
    public string[] WidgetOrder { get; init; } = [.. WidgetIds.DefaultOrder];

    /// <summary>A thin vertical line between widgets that sit next to each other.</summary>
    public bool WidgetSeparators { get; init; } = true;

    public IconStyle IconStyle { get; init; } = IconStyle.Default;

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

    public AlertSettings Alerts { get; init; } = new();

    public PomodoroSettings Pomodoro { get; init; } = new();

    public TimerSettings Timer { get; init; } = new();

    public CountdownSettings Countdown { get; init; } = new();

    public ClipboardSettings Clipboard { get; init; } = new();

    public FpsSettings Fps { get; init; } = new();

    /// <summary>The connection to Home Assistant (off until set up).</summary>
    public HomeAssistantSettings HomeAssistant { get; init; } = new();

    /// <summary>The home widget's entities and hotkeys.</summary>
    public HomeSettings Home { get; init; } = new();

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
        WidgetIds.Pomodoro => PomodoroWidget,
        WidgetIds.Timer => TimerWidget,
        WidgetIds.Countdown => CountdownWidget,
        WidgetIds.Clipboard => ClipboardWidget,
        WidgetIds.Tools => ToolsWidget,
        WidgetIds.Mouse => MouseWidget,
        WidgetIds.Headset => HeadsetWidget,
        WidgetIds.Home => HomeWidget,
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
        PomodoroWidget = NormalizeWidget(PomodoroWidget, WidgetSide.Left),
        TimerWidget = NormalizeWidget(TimerWidget, WidgetSide.Left),
        CountdownWidget = NormalizeWidget(CountdownWidget, WidgetSide.Left),
        ClipboardWidget = NormalizeWidget(ClipboardWidget, WidgetSide.Right, enabled: false),
        ToolsWidget = NormalizeWidget(ToolsWidget, WidgetSide.BesideStart),
        MouseWidget = NormalizeWidget(MouseWidget, WidgetSide.Right),
        HeadsetWidget = NormalizeWidget(HeadsetWidget, WidgetSide.Right),
        HomeWidget = NormalizeWidget(HomeWidget, WidgetSide.Right),
        YouTube = (YouTube ?? new()).Normalized(),
        Updates = Updates ?? new(),
        Alerts = (Alerts ?? new()).Normalized(),
        Pomodoro = (Pomodoro ?? new()).Normalized(),
        Timer = (Timer ?? new()).Normalized(),
        Countdown = (Countdown ?? new()).Normalized(),
        Clipboard = (Clipboard ?? new()).Normalized(),
        Fps = Fps ?? new(),
        HomeAssistant = (HomeAssistant ?? new()).Normalized(),
        Home = (Home ?? new()).Normalized(),
        WidgetOrder = NormalizeOrder(WidgetOrder),
        IconStyle = Enum.IsDefined(IconStyle) ? IconStyle : IconStyle.Default,
    };

    /// <summary>Position of a widget in <see cref="WidgetOrder"/> (lower: further left).</summary>
    public int OrderOf(string widgetId)
    {
        int i = Array.IndexOf(WidgetOrder, widgetId);
        return i >= 0 ? i : WidgetOrder.Length + WidgetIds.All.ToList().IndexOf(widgetId);
    }

    /// <summary>
    /// The widget is on the taskbars (where a monitor does not leave it out): it is enabled, the
    /// countdown also needs a date to count down to, the home widget an entity and Home Assistant's address.
    /// </summary>
    public bool ShowsWidget(string widgetId) =>
        Widget(widgetId).Enabled && widgetId switch
        {
            WidgetIds.Countdown => Countdown.Dates.Length > 0,
            WidgetIds.Home => HasHomePanel,
            _ => true,
        };

    /// <summary>The home panel has something to show: an entity, and Home Assistant's address to reach it.</summary>
    public bool HasHomePanel => Home.Tiles.Length > 0 && HomeAssistant.Url.Length > 0;

    /// <summary>
    /// The widgets of one side the taskbar shows, left to right (see <see cref="ShowsWidget"/>).
    /// </summary>
    public IReadOnlyList<string> WidgetsOn(WidgetSide side) =>
        WidgetIds.All.Where(id => ShowsWidget(id) && Widget(id).Side == side).OrderBy(OrderOf).ToList();

    /// <summary>
    /// Moves a widget one place left (-1) or right (+1) among the shown widgets of its side; at
    /// the end of the side nothing changes. The widgets elsewhere keep their positions.
    /// </summary>
    public PulseSettings MoveWidget(string widgetId, int direction)
    {
        var row = WidgetsOn(Widget(widgetId).Side).ToList();
        int i = row.IndexOf(widgetId);
        int j = i + Math.Sign(direction);
        if (i < 0 || direction == 0 || j < 0 || j >= row.Count) return this;

        var order = NormalizeOrder(WidgetOrder).ToArray();
        int a = Array.IndexOf(order, widgetId), b = Array.IndexOf(order, row[j]);
        (order[a], order[b]) = (order[b], order[a]);
        return this with { WidgetOrder = order };
    }

    /// <summary>True when the taskbar widgets have to be rebuilt to reflect the change.</summary>
    public bool AffectsTaskbar(PulseSettings other) =>
        SystemWidget != other.SystemWidget ||
        MediaWidget != other.MediaWidget ||
        AudioWidget != other.AudioWidget ||
        PomodoroWidget != other.PomodoroWidget ||
        TimerWidget != other.TimerWidget ||
        CountdownWidget != other.CountdownWidget ||
        Countdown.Format != other.Countdown.Format ||
        Countdown.Dates.Length > 0 != other.Countdown.Dates.Length > 0 ||
        ClipboardWidget != other.ClipboardWidget ||
        ToolsWidget != other.ToolsWidget ||
        MouseWidget != other.MouseWidget ||
        HeadsetWidget != other.HeadsetWidget ||
        HomeWidget != other.HomeWidget ||
        HasHomePanel != other.HasHomePanel ||
        !SameMonitors(Monitors, other.Monitors) ||
        Visualizer != other.Visualizer ||
        VisualizerColor != other.VisualizerColor ||
        MediaButtons != other.MediaButtons ||
        !WidgetOrder.SequenceEqual(other.WidgetOrder) ||
        WidgetSeparators != other.WidgetSeparators ||
        IconStyle != other.IconStyle ||
        Accent != other.Accent;

    /// <summary>
    /// Every known widget once: the listed ones in their order (unknown ids and repeats dropped),
    /// then the missing ones in the default order. A list that is fine already is returned as is.
    /// </summary>
    private static string[] NormalizeOrder(string[]? order)
    {
        var result = new List<string>(WidgetIds.All.Count);
        foreach (var id in order ?? [])
        {
            var known = WidgetIds.All.FirstOrDefault(k => string.Equals(k, id, StringComparison.OrdinalIgnoreCase));
            if (known is not null && !result.Contains(known)) result.Add(known);
        }
        foreach (var id in WidgetIds.DefaultOrder)
            if (!result.Contains(id)) result.Add(id);
        return order is not null && order.SequenceEqual(result, StringComparer.Ordinal) ? order : [.. result];
    }

    private static WidgetSettings NormalizeWidget(WidgetSettings? widget, WidgetSide defaultSide, bool enabled = true) =>
        widget is null ? new() { Side = defaultSide, Enabled = enabled }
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
