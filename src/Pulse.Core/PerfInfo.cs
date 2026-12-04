using System.Diagnostics;

namespace Pulse.Core;

/// <summary>Pulse's own resource usage, for the control pipe and the periodic perf log.</summary>
public static class PerfInfo
{
    private static readonly object Gate = new();
    private static TimeSpan _lastCpu;
    private static long _lastTimestamp;

    /// <summary>
    /// One line: average CPU since start and since the previous call (both as a share of all
    /// logical processors, as Task Manager shows it), memory, threads, handles and GC counts.
    /// </summary>
    public static string Describe()
    {
        using var p = Process.GetCurrentProcess();
        p.Refresh();
        var uptime = DateTime.Now - p.StartTime;
        var cpu = p.TotalProcessorTime;
        int cpus = Environment.ProcessorCount;
        double avgPercent = cpu.TotalMilliseconds / (uptime.TotalMilliseconds * cpus) * 100;

        string recent;
        lock (Gate)
        {
            long now = Stopwatch.GetTimestamp();
            if (_lastTimestamp != 0)
            {
                double wallMs = Stopwatch.GetElapsedTime(_lastTimestamp, now).TotalMilliseconds;
                double recentPercent = (cpu - _lastCpu).TotalMilliseconds / (wallMs * cpus) * 100;
                recent = $" sinceLast={recentPercent:0.000}% over {wallMs / 1000:0} s";
            }
            else
            {
                recent = "";
            }
            _lastCpu = cpu;
            _lastTimestamp = now;
        }

        return $"uptime={(int)uptime.TotalHours:00}:{uptime:mm\\:ss} cpuTotal={cpu.TotalMilliseconds:0} ms " +
               $"avgCpu={avgPercent:0.000}%{recent} (of {cpus} logical CPUs) " +
               $"workingSet={p.WorkingSet64 / 1024 / 1024} MB private={p.PrivateMemorySize64 / 1024 / 1024} MB " +
               $"managedHeap={GC.GetTotalMemory(false) / 1024 / 1024} MB threads={p.Threads.Count} handles={p.HandleCount} " +
               $"gc0/1/2={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}";
    }
}
