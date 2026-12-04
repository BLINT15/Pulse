using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Pulse.Core;

/// <summary>
/// Where Pulse's CPU time and memory go: CPU per thread (by the names .NET gives the OS threads)
/// and the working set split into private / shared pages and by module. For profiling from the
/// control pipe ("perf threads", "perf memory"); not cheap, never call it on a timer.
/// </summary>
public static unsafe partial class PerfDetails
{
    private const uint THREAD_QUERY_LIMITED_INFORMATION = 0x0800;

    private static readonly object Gate = new();
    private static Dictionary<int, TimeSpan> _lastThreadCpu = new();
    private static long _lastThreadsAt;

    /// <summary>CPU time per thread since start and since the previous call, busiest first.</summary>
    public static string DescribeThreads()
    {
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        var rows = new List<(int Id, string Name, TimeSpan Total, TimeSpan Recent)>();
        Dictionary<int, TimeSpan> previous;
        double wallMs;
        lock (Gate)
        {
            previous = _lastThreadCpu;
            long now = Stopwatch.GetTimestamp();
            wallMs = _lastThreadsAt == 0 ? 0 : Stopwatch.GetElapsedTime(_lastThreadsAt, now).TotalMilliseconds;
            _lastThreadsAt = now;
            var current = new Dictionary<int, TimeSpan>();
            foreach (ProcessThread t in process.Threads)
            {
                TimeSpan total;
                try { total = t.TotalProcessorTime; }
                catch (Exception) { continue; } // exited meanwhile
                current[t.Id] = total;
                var recent = previous.TryGetValue(t.Id, out var before) ? total - before : total;
                rows.Add((t.Id, ThreadName(t.Id), total, recent));
            }
            _lastThreadCpu = current;
        }

        var sb = new StringBuilder();
        int cpus = Environment.ProcessorCount;
        sb.AppendLine(wallMs > 0
            ? $"threads={rows.Count}; 'recent' covers the last {wallMs / 1000:0} s ({cpus} logical CPUs)"
            : $"threads={rows.Count}; call again for per-interval figures");
        // Threads without a name are grouped: native runtime, WPF and COM helper threads.
        foreach (var group in rows.GroupBy(r => r.Name).OrderByDescending(g => g.Sum(r => r.Total.TotalMilliseconds)))
        {
            double totalMs = group.Sum(r => r.Total.TotalMilliseconds);
            double recentMs = group.Sum(r => r.Recent.TotalMilliseconds);
            string recent = wallMs > 0 ? $"  recent {recentMs,7:0} ms = {recentMs / (wallMs * cpus) * 100:0.000}%" : "";
            sb.AppendLine($"  {group.Key,-34} x{group.Count(),-2} total {totalMs,8:0} ms{recent}");
        }
        return sb.ToString();
    }

    /// <summary>
    /// The working set split into private pages (what Task Manager's "Memory" column shows)
    /// and shared ones, and the biggest owners: the heap/stack ("private data") and each module.
    /// </summary>
    public static string DescribeMemory()
    {
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        var handle = process.Handle;

        // QueryWorkingSet: a count, then one entry per resident page (bits 0-4 flags, bit 8 shared, 12+ page).
        nuint size = (nuint)(IntPtr.Size * (1 + 200_000));
        var buffer = (nuint*)NativeMemory.Alloc(size);
        try
        {
            if (!QueryWorkingSet(handle, buffer, (uint)size))
                return $"QueryWorkingSet failed ({Marshal.GetLastPInvokeError()})";
            long count = (long)buffer[0];
            const long pageSize = 4096;
            var pages = new List<(nuint Address, bool Shared)>((int)Math.Min(count, 200_000));
            for (long i = 1; i <= count && i < 200_000; i++)
            {
                nuint entry = buffer[i];
                pages.Add((entry & ~(nuint)0xFFF, (entry & 0x100) != 0));
            }

            // Owners: loaded modules by address range; the rest by region type.
            var modules = new List<(nuint Start, nuint End, string Name)>();
            foreach (ProcessModule m in process.Modules)
            {
                nuint start = (nuint)(nint)m.BaseAddress;
                modules.Add((start, start + (nuint)m.ModuleMemorySize, m.ModuleName));
                m.Dispose();
            }
            modules.Sort((a, b) => a.Start.CompareTo(b.Start));

            var byOwner = new Dictionary<string, (long Private, long Shared)>();
            long privatePages = 0, sharedPages = 0;
            var regions = new RegionClassifier(handle);
            pages.Sort((a, b) => a.Address.CompareTo(b.Address)); // neighbours share a region: fewer queries
            foreach (var (address, shared) in pages)
            {
                if (shared) sharedPages++; else privatePages++;
                string owner = ModuleAt(modules, address) ?? regions.Classify(address);
                byOwner.TryGetValue(owner, out var c);
                byOwner[owner] = shared ? (c.Private, c.Shared + 1) : (c.Private + 1, c.Shared);
            }

            static string Mb(long pages) => $"{pages * pageSize / 1024.0 / 1024.0,6:0.0} MB";
            var sb = new StringBuilder();
            sb.AppendLine($"working set {Mb(pages.Count)} = private {Mb(privatePages)} (Task Manager 'Memory') + shared {Mb(sharedPages)}; " +
                          $"commit (private bytes) {process.PrivateMemorySize64 / 1024 / 1024} MB, managed heap {GC.GetTotalMemory(false) / 1024 / 1024} MB");
            var gc = GC.GetGCMemoryInfo();
            var ephemeral = GC.GetGCMemoryInfo(GCKind.Ephemeral);
            sb.AppendLine($"GC: heap {gc.HeapSizeBytes / 1024 / 1024} MB, committed {gc.TotalCommittedBytes / 1024 / 1024} MB, " +
                          $"gen0 before the last ephemeral GC {ephemeral.GenerationInfo[0].SizeBeforeBytes / 1024} KB (~ the gen0 budget), " +
                          $"collections {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}; " +
                          $"JIT: {System.Runtime.JitInfo.GetCompiledMethodCount()} methods, {System.Runtime.JitInfo.GetCompiledILBytes() / 1024} KB IL");
            sb.AppendLine("  owner                                        private     shared");
            foreach (var (owner, c) in byOwner.OrderByDescending(p => p.Value.Private + p.Value.Shared).Take(30))
                sb.AppendLine($"  {owner,-43} {Mb(c.Private)} {Mb(c.Shared)}");
            return sb.ToString();
        }
        finally
        {
            NativeMemory.Free(buffer);
        }
    }

    /// <summary>Test: how much an aggressive, compacting full GC gives back (commit before and after).</summary>
    public static string CollectAggressively()
    {
        using var before = Process.GetCurrentProcess();
        long commitBefore = before.PrivateMemorySize64, gcBefore = GC.GetGCMemoryInfo().TotalCommittedBytes;
        var sw = Stopwatch.StartNew();
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        sw.Stop();
        using var after = Process.GetCurrentProcess();
        long commitAfter = after.PrivateMemorySize64, gcAfter = GC.GetGCMemoryInfo().TotalCommittedBytes;
        var config = string.Join(", ", GC.GetConfigurationVariables().OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}"));
        return $"aggressive GC in {sw.ElapsedMilliseconds} ms: private bytes {commitBefore / 1024 / 1024} -> {commitAfter / 1024 / 1024} MB, " +
               $"GC committed {gcBefore / 1024 / 1024} -> {gcAfter / 1024 / 1024} MB{Environment.NewLine}GC config: {config}";
    }

    private static string? ModuleAt(List<(nuint Start, nuint End, string Name)> modules, nuint address)
    {
        int lo = 0, hi = modules.Count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            var m = modules[mid];
            if (address < m.Start) hi = mid - 1;
            else if (address >= m.End) lo = mid + 1;
            else return m.Name;
        }
        return null;
    }

    /// <summary>
    /// Names what a non-module page belongs to: the GC heap (found from the address of a fresh
    /// object), a native heap (heap handles are their first segment's base), JIT/stub code
    /// (executable private memory), or a mapped file by its name.
    /// </summary>
    private sealed class RegionClassifier
    {
        private readonly nint _process;
        private readonly nuint _gcBase;
        private readonly HashSet<nuint> _heapBases = new();
        private readonly Dictionary<nuint, string> _mappedNames = new();
        private nuint _regionStart, _regionEnd;
        private string _regionOwner = "";

        public RegionClassifier(nint process)
        {
            _process = process;
            var probe = new byte[64];
            fixed (byte* p = probe)
            {
                MEMORY_BASIC_INFORMATION info;
                if (VirtualQueryEx(process, (nuint)p, &info, (nuint)sizeof(MEMORY_BASIC_INFORMATION)) != 0)
                    _gcBase = info.AllocationBase;
            }
            GC.KeepAlive(probe);

            var heaps = new nint[256];
            fixed (nint* h = heaps)
            {
                uint count = GetProcessHeaps((uint)heaps.Length, h);
                for (int i = 0; i < Math.Min(count, (uint)heaps.Length); i++) _heapBases.Add((nuint)heaps[i]);
            }
        }

        public string Classify(nuint address)
        {
            if (address >= _regionStart && address < _regionEnd) return _regionOwner;
            MEMORY_BASIC_INFORMATION info;
            if (VirtualQueryEx(_process, address, &info, (nuint)sizeof(MEMORY_BASIC_INFORMATION)) == 0) return "(unknown)";
            _regionStart = info.BaseAddress;
            _regionEnd = info.BaseAddress + info.RegionSize;
            _regionOwner = info.Type switch
            {
                0x20000 when info.AllocationBase == _gcBase => "(GC heap)",
                0x20000 when _heapBases.Contains(info.AllocationBase) => "(native heaps)",
                0x20000 when (info.Protect & 0xF0) != 0 => "(private code: JIT, stubs)",
                0x20000 => "(private: stacks, runtime, other)",
                0x40000 => "(mapped) " + MappedName(info.AllocationBase),
                0x1000000 => "(other image)",
                _ => "(other)",
            };
            return _regionOwner;
        }

        private string MappedName(nuint allocationBase)
        {
            if (_mappedNames.TryGetValue(allocationBase, out var name)) return name;
            var buffer = stackalloc char[512];
            uint length = GetMappedFileNameW(_process, allocationBase, buffer, 512);
            name = length == 0 ? "(no name)" : Path.GetFileName(new string(buffer, 0, (int)length));
            _mappedNames[allocationBase] = name;
            return name;
        }
    }

    private static string ThreadName(int id)
    {
        nint thread = OpenThread(THREAD_QUERY_LIMITED_INFORMATION, false, (uint)id);
        if (thread == 0) return "(no access)";
        try
        {
            if (GetThreadDescription(thread, out var text) < 0 || text == 0) return "(unnamed)";
            try
            {
                string name = Marshal.PtrToStringUni(text) ?? "";
                return name.Length == 0 ? "(unnamed)" : name;
            }
            finally
            {
                LocalFree(text);
            }
        }
        finally
        {
            CloseHandle(thread);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORY_BASIC_INFORMATION
    {
        public nuint BaseAddress;
        public nuint AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public nuint RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint OpenThread(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint threadId);

    [LibraryImport("kernel32.dll")]
    private static partial int GetThreadDescription(nint thread, out nint description);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryWorkingSet(nint process, void* buffer, uint size);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetProcessHeaps(uint count, nint* heaps);

    [LibraryImport("psapi.dll")]
    private static partial uint GetMappedFileNameW(nint process, nuint address, char* fileName, uint size);

    [LibraryImport("kernel32.dll")]
    private static partial nuint VirtualQueryEx(nint process, nuint address, MEMORY_BASIC_INFORMATION* info, nuint length);
}
