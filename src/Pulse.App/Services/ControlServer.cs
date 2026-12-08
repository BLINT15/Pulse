using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using Pulse.Core;
using Pulse.Core.Input;
using Pulse.Core.Settings;
using Pulse.Media;
using Pulse.Media.Audio;
using Pulse.Sensors;
using Pulse.Sensors.Providers;
using Pulse.Taskbar;

namespace Pulse.App.Services;

/// <summary>What the control pipe can ask of the app (each returns a status line where it says so).</summary>
/// <param name="ShowFlyout">Opens the flyout of widget id at taskbar #i (main UI thread).</param>
/// <param name="ShowLockKey">Shows the indicator of a key, optionally on the monitor of taskbar #i (main UI thread).</param>
internal sealed record ControlHooks(
    Func<string, int, string> ShowFlyout,
    Action HideFlyouts,
    Func<LockKey, int?, string> ShowLockKey,
    Func<string> DescribeKeys,
    Func<string> DescribeHotkeys,
    Action ToggleMicrophone,
    Func<int?, string> ShowMicrophone,
    Action<int> ShowSettings,
    Func<string, string> GameMode,
    Func<string, string> Pomodoro,
    Func<string, string> Timer,
    Func<string, string> Countdown,
    Func<string, string, string> Battery,
    Func<string, string> Alerts,
    Func<string, string> Clipboard,
    Func<string, string> YouTube,
    Func<string, string> Update,
    Func<string, string> Fps,
    Func<string, string> HomeAssistant,
    Func<string, string> Home);

/// <summary>
/// Local control channel (named pipe, current user only) so the app can be driven from a
/// script during development: scripts/pulsectl.ps1 status | rebuild | freeze-taskbar 8 | ...
/// </summary>
internal sealed partial class ControlServer : IDisposable
{
    public const string PipeName = "Pulse.Control";
    public const string EndMarker = "<END>";

    private readonly TaskbarManager _manager;
    private readonly SensorService _sensors;
    private readonly MediaService _media;
    private readonly AudioVisualizer _visualizer;
    private readonly AudioDevices _audio;
    private readonly SettingsStore _settings;
    private readonly ControlHooks _hooks;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;

    public ControlServer(TaskbarManager manager, SensorService sensors, MediaService media, AudioVisualizer visualizer,
        AudioDevices audio, SettingsStore settings, ControlHooks hooks)
    {
        _manager = manager;
        _sensors = sensors;
        _media = media;
        _visualizer = visualizer;
        _audio = audio;
        _settings = settings;
        _hooks = hooks;
    }

    public void Start() => _loop = Task.Run(() => LoopAsync(_cts.Token));

    /// <summary>Lets the running Pulse bring a window to the front (we were started by the user, it was not).</summary>
    public static void AllowAnyForeground() => AllowSetForegroundWindow(-1); // ASFW_ANY

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);

    /// <summary>Client side: sends one command to the running Pulse. Returns its answer, or null if it is not reachable.</summary>
    public static string? TrySend(string command, TimeSpan timeout)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            client.Connect((int)timeout.TotalMilliseconds);
            using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
            using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            writer.WriteLine(command);
            var answer = new StringBuilder();
            while (reader.ReadLine() is { } line && line != EndMarker) answer.AppendLine(line);
            return answer.ToString();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
                await using var writer = new StreamWriter(server, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false) ?? string.Empty;
                string response;
                try { response = Handle(line.Trim()); }
                catch (Exception ex) { response = $"ERROR {ex.Message}"; }
                await writer.WriteAsync(response.TrimEnd() + "\n" + EndMarker + "\n").ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Log.Warn($"Control pipe error: {ex.Message}");
                await Task.Delay(250, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private string Handle(string command)
    {
        var parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string verb = parts.Length > 0 ? parts[0].ToLowerInvariant() : "";
        string arg = parts.Length > 1 ? parts[1].ToLowerInvariant() : "";
        int seconds = int.TryParse(arg, out var s) ? Math.Clamp(s, 1, 30) : 8;

        Log.Info($"Control command: {command}");
        switch (verb)
        {
            case "ping":
                return "pong";
            case "status":
                return _manager.DescribeStatus();
            case "perf":
                return arg switch
                {
                    "threads" => PerfDetails.DescribeThreads(),
                    "memory" => PerfDetails.DescribeMemory(),
                    "gc" => PerfDetails.CollectAggressively(),
                    _ => PerfInfo.Describe(),
                };
            case "sensors":
                return _sensors.Describe();
            case "fault":
                // Test of the fault isolation: fault <widget id> post|render|apply
                return parts.Length >= 3 ? _manager.InjectFault(arg, parts[2].ToLowerInvariant()) : "usage: fault <widget id> post|render|apply";
            case "game-mode":
                // Test: game-mode on|off forces it, auto goes back to detection; no argument reports.
                return _hooks.GameMode(arg);
            case "faults":
                return _manager.Health.Describe(DateTime.UtcNow);
            case "pomodoro":
                return Application.Current.Dispatcher.Invoke(() => _hooks.Pomodoro(arg),
                    System.Windows.Threading.DispatcherPriority.Normal, CancellationToken.None, TimeSpan.FromSeconds(5));
            case "pomodoro-flyout":
                return ShowFlyout("pomodoro", arg);
            case "timer":
                // timer set 7:30, timer start 90s, timer lap, ...: the rest of the line.
                return Application.Current.Dispatcher.Invoke(() => _hooks.Timer(string.Join(' ', parts.Skip(1)).ToLowerInvariant()),
                    System.Windows.Threading.DispatcherPriority.Normal, CancellationToken.None, TimeSpan.FromSeconds(5));
            case "timer-flyout":
                return ShowFlyout("timer", arg);
            case "countdown":
                return Application.Current.Dispatcher.Invoke(() => _hooks.Countdown(arg),
                    System.Windows.Threading.DispatcherPriority.Normal, CancellationToken.None, TimeSpan.FromSeconds(5));
            case "countdown-flyout":
                return ShowFlyout("countdown", arg);
            case "mouse" or "headset":
                // mouse, headset refresh, mouse test 15 asleep, mouse test off (no UI thread needed).
                return _hooks.Battery(verb, string.Join(' ', parts.Skip(1)).ToLowerInvariant());
            case "mouse-flyout" or "headset-flyout":
                return ShowFlyout(verb[..^"-flyout".Length], arg);
            case "alerts":
                // alerts: state and values; alerts test <kind>: a sample notification (made-up numbers).
                return _hooks.Alerts(string.Join(' ', parts.Skip(1)).ToLowerInvariant());
            case "clipboard":
                return Application.Current.Dispatcher.Invoke(() => _hooks.Clipboard(arg),
                    System.Windows.Threading.DispatcherPriority.Normal, CancellationToken.None, TimeSpan.FromSeconds(5));
            case "clipboard-flyout":
                return ShowFlyout("clipboard", arg);
            case "update":
                return Application.Current.Dispatcher.Invoke(() => _hooks.Update(arg),
                    System.Windows.Threading.DispatcherPriority.Normal, CancellationToken.None, TimeSpan.FromSeconds(5));
            case "tools-flyout":
                return ShowFlyout("tools", arg);
            case "youtube" or "video":
                // The rest of the line as typed: links are case sensitive, folders may contain spaces.
                string rest = command[parts[0].Length..].Trim();
                return Application.Current.Dispatcher.Invoke(() => _hooks.YouTube(rest),
                    System.Windows.Threading.DispatcherPriority.Normal, CancellationToken.None, TimeSpan.FromSeconds(5));
            case "home-assistant" or "ha":
                return _hooks.HomeAssistant(arg);
            case "home":
                // home, home list, home run light.kitchen toggle, home hotkey 0: the rest of the line.
                return _hooks.Home(string.Join(' ', parts.Skip(1)).ToLowerInvariant());
            case "home-flyout":
                return ShowFlyout("home", arg);
            case "fps":
                return _hooks.Fps(string.Join(' ', parts.Skip(1)).ToLowerInvariant());
            case "cpu-metric":
                if (arg is "utility" or "time")
                    _sensors.CpuMetric = arg == "time" ? CpuMetric.Time : CpuMetric.Utility;
                return $"cpu metric: {_sensors.CpuMetric}";
            case "flyout":
                return ShowFlyout("system", arg);
            case "media-flyout":
                return ShowFlyout("media", arg);
            case "audio-flyout":
                return ShowFlyout("audio", arg);
            case "flyout-hide":
                Application.Current.Dispatcher.BeginInvoke(_hooks.HideFlyouts);
                return "ok";
            case "media":
                return _media.Describe();
            case "media-toggle":
                _media.TogglePlayPause();
                return "sent (see the log for the result)";
            case "media-next":
                _media.Next();
                return "sent (see the log for the result)";
            case "media-prev":
                _media.Previous();
                return "sent (see the log for the result)";
            case "media-seek":
                if (!double.TryParse(arg, System.Globalization.CultureInfo.InvariantCulture, out var at) || at < 0) return "usage: media-seek <seconds>";
                _media.Seek(TimeSpan.FromSeconds(at));
                return "sent (see the log for the result)";
            case "keys":
                return _hooks.DescribeKeys();
            case "osd":
                LockKey? key = arg switch
                {
                    "" or "caps" => LockKey.CapsLock,
                    "num" => LockKey.NumLock,
                    "scroll" => LockKey.ScrollLock,
                    "insert" => LockKey.Insert,
                    _ => null,
                };
                int? onTaskbar = parts.Length > 2 && int.TryParse(parts[2], out var tb) ? tb : null;
                if (arg == "mic")
                    return Application.Current.Dispatcher.Invoke(() => _hooks.ShowMicrophone(onTaskbar),
                        System.Windows.Threading.DispatcherPriority.Normal, CancellationToken.None, TimeSpan.FromSeconds(5));
                if (key is not { } k) return "usage: osd caps|num|scroll|insert|mic [taskbar#]";
                return Application.Current.Dispatcher.Invoke(() => _hooks.ShowLockKey(k, onTaskbar),
                    System.Windows.Threading.DispatcherPriority.Normal, CancellationToken.None, TimeSpan.FromSeconds(5));
            case "audio":
                return _audio.Describe().TrimEnd() + "\n" + _hooks.DescribeHotkeys();
            case "audio-default":
                // Makes output #i (see "audio") the default device. Test with the current one: no audible change.
                if (!int.TryParse(arg, out var oi) || oi < 0 || oi >= _audio.Current.Outputs.Count) return "usage: audio-default <output #>";
                _audio.SetDefaultOutput(_audio.Current.Outputs[oi].Id);
                return $"switching to {_audio.Current.Outputs[oi].Name} (see the log for the result)";
            case "audio-volume":
                if (_audio.Current.Output is not { } output) return "no output";
                if (!int.TryParse(arg, out var percent) || percent is < 0 or > 100) return $"usage: audio-volume <0-100> (now {output.Volume * 100:0})";
                _audio.SetVolume(output.Id, percent / 100f);
                return $"volume of {output.Name}: {percent}%";
            case "mic-toggle":
                Application.Current.Dispatcher.BeginInvoke(_hooks.ToggleMicrophone);
                return "sent (see the log for the result)";
            case "settings":
                int page = int.TryParse(arg, out var pg) ? pg : -1;
                Application.Current.Dispatcher.BeginInvoke(() => _hooks.ShowSettings(page));
                return "ok";
            case "settings-get":
                return $"{_settings.FilePath} (loaded from {_settings.LoadedFrom})\n{SettingsStore.Serialize(_settings.Current)}";
            case "settings-set":
                return SetSetting(command);
            case "autostart":
                if (arg == "on") Autostart.Enable();
                else if (arg == "off") Autostart.Disable();
                return Autostart.Describe();
            case "viz":
                return _visualizer.Describe();
            case "viz-force":
                _visualizer.ForceCapture = arg == "on";
                return _visualizer.Describe();
            case "viz-device-change":
                _visualizer.SimulateDeviceChange();
                return "ok";
            case "rebuild":
                _manager.RequestRebuild("control pipe");
                return "ok";
            case "reprobe":
                _manager.RequestReprobe("control pipe");
                return "ok";
            case "freeze-taskbar":
                _manager.FreezeUiThread(TimeSpan.FromSeconds(seconds));
                return $"taskbar UI thread blocked for {seconds} s";
            case "freeze-main":
                Application.Current.Dispatcher.BeginInvoke(() =>
                {
                    Log.Warn($"FREEZE TEST: blocking the main UI thread for {seconds} s");
                    Thread.Sleep(TimeSpan.FromSeconds(seconds));
                    Log.Warn("FREEZE TEST: main UI thread released");
                });
                return $"main UI thread blocked for {seconds} s";
            case "exit":
                Application.Current.Dispatcher.BeginInvoke(() => Application.Current.Shutdown());
                return "bye";
            default:
                return "commands: ping | status | perf [threads|memory|gc] | sensors | cpu-metric [utility|time] | flyout [taskbar#] | " +
                       "media-flyout [taskbar#] | audio-flyout [taskbar#] | pomodoro-flyout [taskbar#] | clipboard-flyout [taskbar#] | tools-flyout [taskbar#] | flyout-hide | " +
                       "pomodoro [start|pause|toggle|skip|reset] | timer [toggle|sw|sw-reset|lap|t|t-reset|set|start|add <length>|mode stopwatch|timer] | countdown [test] | mouse|headset [refresh|test <0-100> [asleep] [charging]|test off] | mouse-flyout|headset-flyout [taskbar#] | alerts [test <kind>] | clipboard [pause|resume|clear] | youtube|video [open [url]|get <url> video|audio [quality] [folder]|cancel <id>|retry <id>|clear|update] | fps [target <pid>|auto|diag on|off] | home-assistant|ha [retry|leftovers|notify-test] | home [retry|list|run <entity> <action>|hotkey <row>] | home-flyout [taskbar#] | audio | audio-default i | audio-volume 0-100 | mic-toggle | " +
                       "fault <widget> post|render|apply | faults | game-mode [on|off|auto] | settings [page#] | settings-get | settings-set path json | autostart [on|off] | update [check|restart] | media | media-toggle | media-next | media-prev | media-seek s | viz | " +
                       "viz-force [on|off] | viz-device-change | keys | osd [caps|num|scroll|insert|mic] [taskbar#] | rebuild | reprobe | freeze-taskbar [s] | freeze-main [s] | exit";
        }
    }

    private string ShowFlyout(string id, string arg)
    {
        int index = int.TryParse(arg, out var i) ? i : 0;
        return Application.Current.Dispatcher.Invoke(() => _hooks.ShowFlyout(id, index),
            System.Windows.Threading.DispatcherPriority.Normal, CancellationToken.None, TimeSpan.FromSeconds(5));
    }

    /// <summary>"settings-set audioWidget.side "left"": changes one value as the settings window would.</summary>
    private string SetSetting(string command)
    {
        var parts = command.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3) return "usage: settings-set <path, e.g. audio.micMuteIndicator> <JSON value, e.g. false or \"Ctrl+Alt+M\">";
        var root = JsonNode.Parse(SettingsStore.Serialize(_settings.Current))!.AsObject();
        var path = parts[1].Split('.');
        var parent = root;
        foreach (var segment in path[..^1])
        {
            if (parent[segment] is not JsonObject child) return $"unknown setting: {parts[1]}";
            parent = child;
        }
        if (!parent.ContainsKey(path[^1])) return $"unknown setting: {parts[1]}";
        JsonNode? value;
        try { value = JsonNode.Parse(parts[2]); }
        catch (System.Text.Json.JsonException) { value = JsonValue.Create(parts[2]); } // a bare word is a string
        parent[path[^1]] = value;
        var updated = _settings.Update(_ => SettingsStore.Deserialize(root.ToJsonString()));
        var shown = JsonNode.Parse(SettingsStore.Serialize(updated))!;
        foreach (var segment in path) shown = shown?[segment];
        var readable = new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        return $"{parts[1]} = {shown?.ToJsonString(readable) ?? "null"}";
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _loop?.Wait(TimeSpan.FromSeconds(1)); } catch { /* shutting down */ }
        _cts.Dispose();
    }
}
