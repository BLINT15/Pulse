using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Pulse.App.Services;
using Pulse.App.Widgets;
using Pulse.Core;
using Pulse.Sensors;
using Pulse.Taskbar;
using Pulse.Taskbar.Hosting;
using Pulse.Widgets.Flyouts;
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
    private SystemFlyoutController? _flyout;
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

        _sensors = new SensorService();
        var flyout = _flyout = new SystemFlyoutController(_sensors, ShowDeveloperWindow, () => Shutdown());

        var modules = new List<ModuleDefinition>
        {
            // Clicks arrive on the taskbar UI thread; the flyout lives on the main UI thread.
            SystemWidget.Definition(_sensors, activation => Dispatcher.BeginInvoke(() => flyout.Toggle(activation))),
        };
        if (HasFlag("--spike")) modules.Add(SpikeWidget.Definition);

        _manager = new TaskbarManager(modules);
        _systemEvents = new SystemEventsWindow(_manager);
        _control = new ControlServer(_manager, _sensors, ShowFlyoutOnTaskbar, flyout.Hide);
        _control.Start();

        if (HasFlag("--dev")) ShowDeveloperWindow();

        _sensors.Start();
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

    /// <summary>Control pipe: open the flyout as if the system widget on taskbar #index was clicked.</summary>
    private string ShowFlyoutOnTaskbar(int index)
    {
        if (_manager is null || _flyout is null) return "not running";
        var status = _manager.Status.FirstOrDefault(s => s.Index == index);
        var placement = status?.Layout?.Placements.FirstOrDefault(p => p.Id == SystemWidget.Request.Id);
        if (status is null || placement is null || placement.Rect.Width <= 0)
            return $"no visible system widget on taskbar #{index}";
        _flyout.ShowAt(placement.Rect, status.Info.Edge);
        return $"flyout opened next to {placement.Rect} on {status.Info.MonitorName}";
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Info("Pulse shutting down");
        _perfTimer?.Dispose();
        _control?.Dispose();
        _systemEvents?.Dispose();
        _manager?.Dispose();
        _sensors?.Dispose();
        if (_perfTimer is not null) Log.Info("Perf at exit: " + PerfInfo.Describe());
        Log.Shutdown(TimeSpan.FromSeconds(2));
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
