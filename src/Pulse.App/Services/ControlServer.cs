using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Windows;
using Pulse.Core;
using Pulse.Core.Input;
using Pulse.Media;
using Pulse.Media.Audio;
using Pulse.Sensors;
using Pulse.Sensors.Providers;
using Pulse.Taskbar;

namespace Pulse.App.Services;

/// <summary>
/// Local control channel (named pipe, current user only) so the app can be driven from a
/// script during development: scripts/pulsectl.ps1 status | rebuild | freeze-taskbar 8 | ...
/// </summary>
internal sealed class ControlServer : IDisposable
{
    public const string PipeName = "Pulse.Control";
    public const string EndMarker = "<END>";

    private readonly TaskbarManager _manager;
    private readonly SensorService _sensors;
    private readonly MediaService _media;
    private readonly AudioVisualizer _visualizer;
    private readonly LockKeyWatcher _lockKeys;
    private readonly Func<string, int, string> _showFlyout;
    private readonly Action _hideFlyouts;
    private readonly Func<LockKey, int?, string> _showLockKey;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;

    /// <param name="showFlyout">Opens the flyout of widget id at taskbar #i (main UI thread); returns a status line.</param>
    public ControlServer(TaskbarManager manager, SensorService sensors, MediaService media, AudioVisualizer visualizer,
        LockKeyWatcher lockKeys, Func<string, int, string> showFlyout, Action hideFlyouts, Func<LockKey, int?, string> showLockKey)
    {
        _lockKeys = lockKeys;
        _showLockKey = showLockKey;
        _manager = manager;
        _sensors = sensors;
        _media = media;
        _visualizer = visualizer;
        _showFlyout = showFlyout;
        _hideFlyouts = hideFlyouts;
    }

    public void Start() => _loop = Task.Run(() => LoopAsync(_cts.Token));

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
                return PerfInfo.Describe();
            case "sensors":
                return _sensors.Describe();
            case "cpu-metric":
                if (arg is "utility" or "time")
                    _sensors.CpuMetric = arg == "time" ? CpuMetric.Time : CpuMetric.Utility;
                return $"cpu metric: {_sensors.CpuMetric}";
            case "flyout":
                return ShowFlyout("system", arg);
            case "media-flyout":
                return ShowFlyout("media", arg);
            case "flyout-hide":
                Application.Current.Dispatcher.BeginInvoke(_hideFlyouts);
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
                return _lockKeys.Describe();
            case "osd":
                LockKey? key = arg switch
                {
                    "" or "caps" => LockKey.CapsLock,
                    "num" => LockKey.NumLock,
                    "scroll" => LockKey.ScrollLock,
                    "insert" => LockKey.Insert,
                    _ => null,
                };
                if (key is not { } k) return "usage: osd caps|num|scroll|insert [taskbar#]";
                int? onTaskbar = parts.Length > 2 && int.TryParse(parts[2], out var tb) ? tb : null;
                return Application.Current.Dispatcher.Invoke(() => _showLockKey(k, onTaskbar),
                    System.Windows.Threading.DispatcherPriority.Normal, CancellationToken.None, TimeSpan.FromSeconds(5));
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
                return "commands: ping | status | perf | sensors | cpu-metric [utility|time] | flyout [taskbar#] | " +
                       "media-flyout [taskbar#] | flyout-hide | media | media-toggle | media-next | media-prev | media-seek s | viz | " +
                       "viz-force [on|off] | viz-device-change | keys | osd [caps|num|scroll|insert] [taskbar#] | rebuild | reprobe | freeze-taskbar [s] | freeze-main [s] | exit";
        }
    }

    private string ShowFlyout(string id, string arg)
    {
        int index = int.TryParse(arg, out var i) ? i : 0;
        return Application.Current.Dispatcher.Invoke(() => _showFlyout(id, index),
            System.Windows.Threading.DispatcherPriority.Normal, CancellationToken.None, TimeSpan.FromSeconds(5));
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _loop?.Wait(TimeSpan.FromSeconds(1)); } catch { /* shutting down */ }
        _cts.Dispose();
    }
}
