using System.Runtime.InteropServices;
using Pulse.Sensors.Interop;
using Pulse.Sensors.Model;

namespace Pulse.Sensors.Providers;

/// <summary>Physical memory like Task Manager: in use = total − available.</summary>
internal static class MemoryProvider
{
    public static MemoryReading? Read()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!SysNative.GlobalMemoryStatusEx(ref status)) return null;

        ulong commit = 0, commitLimit = 0, cache = 0;
        var perf = new PERFORMANCE_INFORMATION { cb = (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>() };
        if (SysNative.GetPerformanceInfo(ref perf, perf.cb))
        {
            ulong page = perf.PageSize;
            commit = perf.CommitTotal * page;
            commitLimit = perf.CommitLimit * page;
            cache = perf.SystemCache * page;
        }

        return new MemoryReading(
            TotalBytes: status.ullTotalPhys,
            UsedBytes: status.ullTotalPhys - status.ullAvailPhys,
            CommitBytes: commit,
            CommitLimitBytes: commitLimit,
            CacheBytes: cache);
    }
}
