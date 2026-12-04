using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Windows;
using Pulse.Core;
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
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;

    public ControlServer(TaskbarManager manager) => _manager = manager;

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
        int seconds = parts.Length > 1 && int.TryParse(parts[1], out var s) ? Math.Clamp(s, 1, 30) : 8;

        Log.Info($"Control command: {command}");
        switch (verb)
        {
            case "ping":
                return "pong";
            case "status":
                return _manager.DescribeStatus();
            case "perf":
                return DescribePerf();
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
                return "commands: ping | status | perf | rebuild | reprobe | freeze-taskbar [s] | freeze-main [s] | exit";
        }
    }

    private static string DescribePerf()
    {
        using var p = Process.GetCurrentProcess();
        p.Refresh();
        var uptime = DateTime.Now - p.StartTime;
        double cpuPercent = p.TotalProcessorTime.TotalMilliseconds / (uptime.TotalMilliseconds * Environment.ProcessorCount) * 100;
        return $"uptime={uptime:hh\\:mm\\:ss} cpuTotal={p.TotalProcessorTime.TotalMilliseconds:0} ms " +
               $"avgCpu={cpuPercent:0.000}% (of all {Environment.ProcessorCount} logical CPUs) " +
               $"workingSet={p.WorkingSet64 / 1024 / 1024} MB private={p.PrivateMemorySize64 / 1024 / 1024} MB " +
               $"managedHeap={GC.GetTotalMemory(false) / 1024 / 1024} MB threads={p.Threads.Count} handles={p.HandleCount} " +
               $"gc0/1/2={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}";
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _loop?.Wait(TimeSpan.FromSeconds(1)); } catch { /* shutting down */ }
        _cts.Dispose();
    }
}
