using System.Diagnostics;
using Pulse.Sensors.Interop;
using Pulse.Sensors.Model;

namespace Pulse.Sensors.Providers;

/// <summary>One process as read from the kernel's process list.</summary>
internal readonly record struct ProcessSample(int Pid, string Name, long CreateTime, long CpuTime100ns, ulong PrivateWorkingSet);

/// <summary>
/// Top processes by CPU and memory, from a single NtQuerySystemInformation call (no per-process
/// handles needed, so it also sees elevated processes). Only runs while someone asks for it.
/// </summary>
internal sealed unsafe class ProcessProvider
{
    // SYSTEM_PROCESS_INFORMATION field offsets on x64.
    private const int OffNext = 0x00;
    private const int OffPrivateWorkingSet = 0x08;
    private const int OffCreateTime = 0x20;
    private const int OffUserTime = 0x28;
    private const int OffKernelTime = 0x30;
    private const int OffNameLength = 0x38;
    private const int OffNameBuffer = 0x40;
    private const int OffPid = 0x50;

    private byte[] _buffer = new byte[1024 * 1024];
    private Dictionary<int, (long Create, long Cpu)> _previous = new();
    private Dictionary<int, (long Create, long Cpu)> _current = new();
    private long _previousTimestamp;

    public ProcessReading? Read(int logicalProcessors, int top = 5)
    {
        var samples = Snapshot();
        if (samples is null) return null;

        long now = Stopwatch.GetTimestamp();
        double elapsed100ns = _previousTimestamp == 0 ? 0 : Stopwatch.GetElapsedTime(_previousTimestamp, now).Ticks;
        _previousTimestamp = now;

        _current.Clear();
        var cpuByPid = new Dictionary<int, double>(samples.Count);
        foreach (var s in samples)
        {
            _current[s.Pid] = (s.CreateTime, s.CpuTime100ns);
            if (elapsed100ns > 0 && _previous.TryGetValue(s.Pid, out var prev) && prev.Create == s.CreateTime)
                cpuByPid[s.Pid] = Math.Max(0, s.CpuTime100ns - prev.Cpu) * 100.0 / (elapsed100ns * logicalProcessors);
        }
        (_previous, _current) = (_current, _previous);

        var groups = Aggregate(samples, cpuByPid);
        return new ProcessReading(
            TopCpu: groups.OrderByDescending(g => g.CpuPercent).Take(top).ToList(),
            TopMemory: groups.OrderByDescending(g => g.PrivateWorkingSetBytes).Take(top).ToList(),
            ProcessCount: samples.Count);
    }

    /// <summary>Groups processes by executable name, like Task Manager's app grouping (roughly).</summary>
    internal static List<ProcessUsage> Aggregate(IReadOnlyList<ProcessSample> samples, IReadOnlyDictionary<int, double> cpuByPid)
    {
        var byName = new Dictionary<string, (int Count, double Cpu, ulong Memory)>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in samples)
        {
            if (s.Pid == 0) continue; // System Idle Process
            double cpu = cpuByPid.TryGetValue(s.Pid, out var c) ? c : 0;
            byName[s.Name] = byName.TryGetValue(s.Name, out var g)
                ? (g.Count + 1, g.Cpu + cpu, g.Memory + s.PrivateWorkingSet)
                : (1, cpu, s.PrivateWorkingSet);
        }
        return byName.Select(kv => new ProcessUsage(DisplayName(kv.Key), kv.Value.Count, kv.Value.Cpu, kv.Value.Memory)).ToList();
    }

    private static string DisplayName(string image) =>
        image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? image[..^4] : image;

    private List<ProcessSample>? Snapshot()
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            fixed (byte* p = _buffer)
            {
                int status = SysNative.NtQuerySystemInformation(SysNative.SystemProcessInformation, p, (uint)_buffer.Length, out uint needed);
                if (status == 0) return Parse(p, _buffer.Length);
                if (status != SysNative.STATUS_INFO_LENGTH_MISMATCH) return null;
                _buffer = new byte[Math.Max((int)needed + 256 * 1024, _buffer.Length * 2)];
            }
        }
        return null;
    }

    private static List<ProcessSample> Parse(byte* p, int length)
    {
        var list = new List<ProcessSample>(512);
        int offset = 0;
        while (offset + OffPid + 8 <= length)
        {
            byte* e = p + offset;
            int pid = (int)*(nint*)(e + OffPid);
            ushort nameBytes = *(ushort*)(e + OffNameLength);
            char* namePtr = *(char**)(e + OffNameBuffer);
            string name = pid == 0 ? "Idle" : namePtr == null ? (pid == 4 ? "System" : $"pid {pid}") : new string(namePtr, 0, nameBytes / 2);
            long cpu = *(long*)(e + OffUserTime) + *(long*)(e + OffKernelTime);
            list.Add(new ProcessSample(pid, name, *(long*)(e + OffCreateTime), cpu, (ulong)*(long*)(e + OffPrivateWorkingSet)));

            uint next = *(uint*)(e + OffNext);
            if (next == 0) break;
            offset += (int)next;
        }
        return list;
    }
}
