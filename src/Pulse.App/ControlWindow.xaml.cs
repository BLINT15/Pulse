using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Pulse.Core;
using Pulse.Taskbar;

namespace Pulse.App;

/// <summary>Developer window: status, log and test buttons. Runs on the main UI thread.</summary>
public partial class ControlWindow : Window
{
    private readonly TaskbarManager _manager;
    private readonly DispatcherTimer _timer;
    private int _lastLogCount = -1;
    private string? _lastLogTail;

    public ControlWindow(TaskbarManager manager)
    {
        _manager = manager;
        InitializeComponent();
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Refresh(), Dispatcher);
        _timer.Start();
        // Closing the developer window only hides the tool; Pulse keeps running on the taskbar.
        Closed += (_, _) => _timer.Stop();
        Refresh();
    }

    private void Refresh()
    {
        if (WindowState == WindowState.Minimized) return;

        StatusBox.Text = _manager.DescribeStatus();

        using var p = Process.GetCurrentProcess();
        PerfText.Text = $"Pulse folyamat: {p.WorkingSet64 / 1024 / 1024} MB munkakészlet · {p.Threads.Count} szál · " +
                        $"CPU-idő összesen {p.TotalProcessorTime.TotalSeconds:0.0} s";

        var lines = Log.RecentLines();
        var tail = lines.Count > 0 ? lines[^1] : null;
        if (lines.Count != _lastLogCount || tail != _lastLogTail)
        {
            _lastLogCount = lines.Count;
            _lastLogTail = tail;
            LogBox.Text = string.Join(Environment.NewLine, lines.TakeLast(250));
            LogBox.ScrollToEnd();
        }
    }

    private void Reprobe_Click(object sender, RoutedEventArgs e) => _manager.RequestReprobe("button");

    private void Rebuild_Click(object sender, RoutedEventArgs e) => _manager.RequestRebuild("button");

    private void FreezeTaskbar_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(this,
            "A tálca-szál 8 másodpercre blokkolva lesz.\n\nAz OK után vidd az egeret a kék Pulse widget fölé, " +
            "majd próbálj a Start gombra vagy egy tálcaikonra kattintani, és figyeld, reagál-e a tálca.",
            "Fagyásteszt – tálca-szál", MessageBoxButton.OK, MessageBoxImage.Information);
        _manager.FreezeUiThread(TimeSpan.FromSeconds(8));
    }

    private void FreezeMain_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(this,
            "A fő szál 8 másodpercre blokkolva lesz (ez az ablak sem fog reagálni).\n\nAz OK után vidd az egeret a widget fölé, " +
            "kattints rá és a tálcára. A widget órájának tovább kell járnia, a tálcának reagálnia kell.",
            "Fagyásteszt – fő szál", MessageBoxButton.OK, MessageBoxImage.Information);
        Dispatcher.BeginInvoke(() =>
        {
            Log.Warn("FREEZE TEST: blocking the main UI thread for 8 s");
            Thread.Sleep(TimeSpan.FromSeconds(8));
            Log.Warn("FREEZE TEST: main UI thread released");
        }, DispatcherPriority.Background);
    }

    private void RestartExplorer_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this,
            "Újraindítsam az Explorert?\n\nA tálca pár másodpercre eltűnik, és a nyitott Fájlkezelő-ablakok bezáródnak.",
            "Explorer újraindítása", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        Log.Warn("Restarting Explorer (user request from control window)");
        Task.Run(async () =>
        {
            foreach (var proc in Process.GetProcessesByName("explorer"))
            {
                try { proc.Kill(); } catch (Exception ex) { Log.Warn($"Killing explorer {proc.Id} failed: {ex.Message}"); }
                finally { proc.Dispose(); }
            }
            await Task.Delay(TimeSpan.FromSeconds(3));
            if (Process.GetProcessesByName("explorer").Length == 0)
            {
                Log.Info("Explorer did not auto-restart, starting it");
                Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
            }
        });
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        if (Log.LogDirectory is { } dir)
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Application.Current.Shutdown();
}
