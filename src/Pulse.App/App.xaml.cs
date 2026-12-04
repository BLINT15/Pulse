using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Pulse.App.Services;
using Pulse.App.Widgets;
using Pulse.Core;
using Pulse.Core.Input;
using Pulse.Media;
using Pulse.Media.Audio;
using Pulse.Sensors;
using Pulse.Taskbar;
using Pulse.Taskbar.Hosting;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Flyouts;
using Pulse.Widgets.Media;
using Pulse.Widgets.Osd;
using Pulse.Widgets.Taskbar;

namespace Pulse.App;

/// <summary>
/// Command line: --dev opens the developer window at start, --spike adds the F0 test widget.
/// </summary>
public partial class App : Application
{
    private static readonly TimeSpan PerfLogInterval = TimeSpan.FromMinutes(10);

    private Mutex? _singleInstance;
    private SensorService? _sensors;
    private TaskbarManager? _manager;
    private SystemEventsWindow? _systemEvents;
    private ControlServer? _control;
    private MediaService? _media;
    private AudioVisualizer? _visualizer;
    private FlyoutController<SystemFlyout>? _systemFlyouts;
    private FlyoutController<MediaFlyout>? _mediaFlyouts;
    private LockKeyWatcher? _lockKeys;
    private LockKeysOsd? _osd;
    private ControlWindow? _devWindow;
    private Timer? _perfTimer;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Thread.CurrentThread.Name = "Pulse.Main";

        _singleInstance = new Mutex(true, @"Local\Pulse.SingleInstance", out bool isFirst);
        if (!isFirst)
        {
            // Later: forward "open settings" to the running instance.
            Shutdown();
            return;
        }

        var logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pulse", "logs");
        Log.Start(logDir);
        Log.Info($"Pulse {typeof(App).Assembly.GetName().Version} starting. pid={Environment.ProcessId} " +
                 $".NET {Environment.Version} os={Environment.OSVersion.Version} args='{string.Join(' ', e.Args)}'");

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("Unhandled exception on main UI thread", args.Exception);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error("Unhandled exception (fatal)", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Unobserved task exception", args.Exception);
            args.SetObserved();
        };

        bool HasFlag(string flag) => e.Args.Contains(flag, StringComparer.OrdinalIgnoreCase);

        // A few small 2D surfaces do not need Direct3D: software rendering keeps the GPU
        // driver's user-mode DLLs (100+ MB on NVIDIA) out of the process. --hw-render restores it.
        if (!HasFlag("--hw-render")) RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        var sensors = _sensors = new SensorService();
        var media = _media = new MediaService();
        _visualizer = new AudioVisualizer(media);
        var systemFlyouts = _systemFlyouts = new FlyoutController<SystemFlyout>(
            () => new SystemFlyout(sensors, ShowDeveloperWindow, () => Shutdown()));
        var mediaFlyouts = _mediaFlyouts = new FlyoutController<MediaFlyout>(() => new MediaFlyout(media));

        var modules = new List<ModuleDefinition>
        {
            // Clicks arrive on the taskbar UI thread; the flyouts live on the main UI thread.
            SystemWidget.Definition(sensors, activation => Dispatcher.BeginInvoke(() => systemFlyouts.Toggle(activation))),
            MediaWidget.Definition(media, _visualizer, activation => Dispatcher.BeginInvoke(() => mediaFlyouts.Toggle(activation))),
        };
        if (HasFlag("--spike")) modules.Add(SpikeWidget.Definition);

        _manager = new TaskbarManager(modules);
        _systemEvents = new SystemEventsWindow(_manager);
        // Caps / Num / Scroll Lock and Insert indicator (FluentFlyout's "lock keys").
        var osd = _osd = new LockKeysOsd();
        _lockKeys = new LockKeyWatcher();
        _lockKeys.Toggled += (key, on) => Log.Debug("Lock keys: " + osd.Show(key, on));

        _control = new ControlServer(_manager, sensors, media, _visualizer, _lockKeys, ShowFlyoutOnTaskbar, HideFlyouts, ShowLockKey);
        _control.Start();

        if (HasFlag("--dev")) ShowDeveloperWindow();

        _sensors.Start();
        // The session manager is requested off the UI thread: its events come on the thread pool anyway.
        _ = Task.Run(media.StartAsync);
        _visualizer.Start();
        _manager.Start();

        _perfTimer = new Timer(_ => Log.Info("Perf: " + PerfInfo.Describe()), null, PerfLogInterval, PerfLogInterval);
    }

    private void ShowDeveloperWindow()
    {
        if (_manager is null) return;
        if (_devWindow is { IsLoaded: true })
        {
            if (_devWindow.WindowState == WindowState.Minimized) _devWindow.WindowState = WindowState.Normal;
            _devWindow.Activate();
            return;
        }
        _devWindow = new ControlWindow(_manager);
        _devWindow.Closed += (_, _) => _devWindow = null;
        _devWindow.Show();
    }

    /// <summary>Control pipe: open a flyout as if widget <paramref name="id"/> on taskbar #index was clicked.</summary>
    private string ShowFlyoutOnTaskbar(string id, int index)
    {
        if (_manager is null || _systemFlyouts is null || _mediaFlyouts is null) return "not running";
        var status = _manager.Status.FirstOrDefault(s => s.Index == index);
        var placement = status?.Layout?.Placements.FirstOrDefault(p => p.Id == id);
        if (status is null || placement is null || placement.Rect.Width <= 0)
            return $"no visible {id} widget on taskbar #{index}";
        Action<RectPx, TaskbarEdge> show = id == MediaWidget.Request.Id ? _mediaFlyouts.ShowAt : _systemFlyouts.ShowAt;
        show(placement.Rect, status.Info.Edge);
        return $"{id} flyout opened next to {placement.Rect} on {status.Info.MonitorName}";
    }

    /// <summary>Control pipe: show the indicator for a key with its current state (no key press needed),
    /// optionally on the monitor of taskbar #index instead of the foreground window's.</summary>
    private string ShowLockKey(LockKey key, int? taskbar)
    {
        if (_osd is null || _manager is null) return "not running";
        RectPx? monitor = null;
        if (taskbar is { } index)
        {
            if (_manager.Status.FirstOrDefault(s => s.Index == index) is not { } status) return $"no taskbar #{index}";
            monitor = status.Info.MonitorBounds;
        }
        return _osd.Show(key, LockKeys.IsOn(key), monitor);
    }

    private void HideFlyouts()
    {
        _systemFlyouts?.Hide();
        _mediaFlyouts?.Hide();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Info("Pulse shutting down");
        _perfTimer?.Dispose();
        _control?.Dispose();
        _systemEvents?.Dispose();
        _manager?.Dispose();
        _lockKeys?.Dispose();
        _osd?.Hide();
        _visualizer?.Dispose();
        _media?.Dispose();
        _sensors?.Dispose();
        if (_perfTimer is not null) Log.Info("Perf at exit: " + PerfInfo.Describe());
        Log.Shutdown(TimeSpan.FromSeconds(2));
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
