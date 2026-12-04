using System.IO;
using System.Windows;
using Pulse.App.Services;
using Pulse.App.Widgets;
using Pulse.Core;
using Pulse.Taskbar;

namespace Pulse.App;

public partial class App : Application
{
    private Mutex? _singleInstance;
    private TaskbarManager? _manager;
    private SystemEventsWindow? _systemEvents;
    private ControlServer? _control;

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

        _manager = new TaskbarManager([SpikeWidget.Definition]);
        _systemEvents = new SystemEventsWindow(_manager);
        _control = new ControlServer(_manager);
        _control.Start();

        if (!e.Args.Contains("--no-window", StringComparer.OrdinalIgnoreCase))
            new ControlWindow(_manager).Show();

        _manager.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Info("Pulse shutting down");
        _control?.Dispose();
        _systemEvents?.Dispose();
        _manager?.Dispose();
        Log.Shutdown(TimeSpan.FromSeconds(2));
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
