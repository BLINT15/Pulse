using Pulse.App.Services;
using Velopack;

namespace Pulse.App;

/// <summary>
/// Entry point. Velopack runs first: when the installer, an update or the uninstaller starts
/// Pulse with one of its hook arguments, it does that work and exits here, before any window
/// exists. A downloaded update is also applied here, at the next start.
/// </summary>
public static class Program
{
    [STAThread]
    public static void Main()
    {
        VelopackApp.Build()
            // A taskbar app is expected to start with Windows; the setting can turn it off.
            .OnFirstRun(_ => Autostart.EnableQuietly())
            // Leave no "start with Windows" entry pointing at a removed exe.
            .OnBeforeUninstallFastCallback(_ => Autostart.DisableIfThisExe())
            .Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
