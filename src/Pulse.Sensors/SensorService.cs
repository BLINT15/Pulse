using System.Diagnostics;
using System.Text;
using Pulse.Core;
using Pulse.Sensors.History;
using Pulse.Sensors.Interop;
using Pulse.Sensors.Model;
using Pulse.Sensors.Providers;

namespace Pulse.Sensors;

/// <summary>
/// Samples every sensor on its own thread (every <see cref="Interval"/>, but once per second while
/// someone wants process data, i.e. a panel is open) and publishes an immutable
/// <see cref="SensorSnapshot"/>. Subscribers are called on the sensor thread and must
/// marshal to their own UI thread (fire-and-forget) without blocking.
/// </summary>
public sealed class SensorService : IDisposable
{
    public const int HistoryLength = 300; // 5 minutes at 1 Hz

    private static readonly TimeSpan FastInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ThrottledInterval = TimeSpan.FromSeconds(5);

    private readonly PdhQuery _pdh;
    private readonly CpuProvider _cpu;
    private readonly GpuProvider _gpu;
    private readonly NetworkProvider _network;
    private readonly ProcessProvider _processes = new();
    private readonly nint _diskRead;
    private readonly nint _diskWrite;
    private readonly nint _diskIdle;
    private readonly Thread _thread;
    private readonly AutoResetEvent _signal = new(false); // stop, or a panel just opened
    private volatile bool _stopping;
    private int _processDemand;
    private long _sequence;
    private long _intervalTicks = FastInterval.Ticks;
    private volatile SensorSnapshot? _latest;
    private volatile bool _throttled;
    private volatile bool _keepGpuDetails;

    public SensorService()
    {
        var cores = CpuTopology.Read();
        var (cpuName, baseMHz) = CpuTopology.ReadNameAndBaseClock();

        _pdh = new PdhQuery();
        _cpu = new CpuProvider(_pdh, cores, baseMHz);
        _diskRead = _pdh.TryAdd(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
        _diskWrite = _pdh.TryAdd(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec");
        _diskIdle = _pdh.TryAdd(@"\PhysicalDisk(_Total)\% Idle Time");
        _pdh.Collect(); // baseline for rate counters

        _gpu = new GpuProvider();
        _network = new NetworkProvider();

        Machine = new MachineInfo(
            CpuName: cpuName,
            LogicalProcessors: cores.Count > 0 ? cores.Count : Environment.ProcessorCount,
            PhysicalCores: cores.Select(c => c.PhysicalCore).Distinct().Count(),
            PerformanceCores: cores.Where(c => c.Kind == CoreKind.Performance).Select(c => c.PhysicalCore).Distinct().Count(),
            EfficiencyCores: cores.Where(c => c.Kind == CoreKind.Efficiency).Select(c => c.PhysicalCore).Distinct().Count(),
            Cores: cores,
            BaseClockMHz: baseMHz,
            GpuName: _gpu.Name,
            GpuStatus: _gpu.Status);

        Log.Info($"Sensors: {Machine.CpuName}, {Machine.PhysicalCores} cores ({Machine.PerformanceCores}P+{Machine.EfficiencyCores}E), " +
                 $"{Machine.LogicalProcessors} threads, base {Machine.BaseClockMHz} MHz; {_gpu.Status}");

        _thread = new Thread(Run) { Name = "Pulse.Sensors", IsBackground = true, Priority = ThreadPriority.BelowNormal };
    }

    public MachineInfo Machine { get; }

    public SensorSnapshot? Latest => _latest;

    public RingBuffer CpuHistory { get; } = new(HistoryLength);
    public RingBuffer GpuHistory { get; } = new(HistoryLength);
    public RingBuffer MemoryHistory { get; } = new(HistoryLength);
    public RingBuffer NetReceiveHistory { get; } = new(HistoryLength);
    public RingBuffer NetSendHistory { get; } = new(HistoryLength);
    public RingBuffer DiskHistory { get; } = new(HistoryLength);

    /// <summary>Time between samples when no panel is open (settings: 1, 2 or 5 s).</summary>
    public TimeSpan Interval
    {
        get => new(Interlocked.Read(ref _intervalTicks));
        set => Interlocked.Exchange(ref _intervalTicks, Math.Clamp(value.Ticks, FastInterval.Ticks, TimeSpan.FromSeconds(10).Ticks));
    }

    /// <summary>Game mode: sample at most every 5 s (an open panel still gets 1 s).</summary>
    public bool Throttled
    {
        get => _throttled;
        set => _throttled = value;
    }

    /// <summary>
    /// Read the GPU details (temperature, power, clocks) in every sample, not only while a panel
    /// shows them: the GPU temperature alert needs them. One driver query, well under a millisecond.
    /// </summary>
    public bool KeepGpuDetails
    {
        get => _keepGpuDetails;
        set => _keepGpuDetails = value;
    }

    public CpuMetric CpuMetric
    {
        get => _cpu.Metric;
        set => _cpu.Metric = value;
    }

    /// <summary>Raised on the sensor thread after every sample.</summary>
    public event Action<SensorSnapshot>? SnapshotReady;

    public void Start() => _thread.Start();

    /// <summary>
    /// Turns on the (more expensive) top-process sampling and the GPU details until the
    /// token is disposed. The first request takes a sample right away instead of at the next tick.
    /// </summary>
    public IDisposable RequestProcesses()
    {
        if (Interlocked.Increment(ref _processDemand) == 1) _signal.Set();
        return new Demand(this);
    }

    private void Run()
    {
        var next = Stopwatch.GetTimestamp();
        while (true)
        {
            var interval = Volatile.Read(ref _processDemand) > 0 ? FastInterval
                : _throttled && Interval < ThrottledInterval ? ThrottledInterval
                : Interval;
            next += (long)(interval.TotalSeconds * Stopwatch.Frequency);
            var wait = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), next);
            if (wait < TimeSpan.Zero)
            {
                // We fell behind (sleep/resume, debugger): restart the schedule instead of bursting.
                next = Stopwatch.GetTimestamp();
                wait = TimeSpan.Zero;
            }
            bool woken = _signal.WaitOne(wait);
            if (_stopping) break;
            if (woken) next = Stopwatch.GetTimestamp(); // a panel opened: sample now, then 1 s apart

            try
            {
                var snapshot = Sample();
                _latest = snapshot;
                Publish(snapshot);
            }
            catch (Exception ex)
            {
                Log.Error("Sensor tick failed", ex);
            }
        }
    }

    private SensorSnapshot Sample()
    {
        long t0 = Stopwatch.GetTimestamp();

        _pdh.Collect();
        var cpu = _cpu.Read(_pdh);
        DiskReading? disk = null;
        if (_pdh.Read(_diskRead) is { } read && _pdh.Read(_diskWrite) is { } write)
            disk = new DiskReading(read, write, Math.Clamp(100 - (_pdh.Read(_diskIdle) ?? 100), 0, 100));
        long t1 = Stopwatch.GetTimestamp();

        var gpu = _gpu.Read(details: _keepGpuDetails || Volatile.Read(ref _processDemand) > 0);
        long t2 = Stopwatch.GetTimestamp();

        var memory = MemoryProvider.Read();
        long t3 = Stopwatch.GetTimestamp();

        var network = _network.Read();
        long t4 = Stopwatch.GetTimestamp();

        ProcessReading? processes = Volatile.Read(ref _processDemand) > 0
            ? _processes.Read(Machine.LogicalProcessors)
            : null;
        long t5 = Stopwatch.GetTimestamp();

        static double Ms(long a, long b) => Stopwatch.GetElapsedTime(a, b).TotalMilliseconds;
        var timings = new SensorTimings(Ms(t0, t1), Ms(t1, t2), Ms(t2, t3), Ms(t3, t4), Ms(t4, t5), Ms(t0, t5));

        if (cpu is not null) CpuHistory.Add((float)cpu.TotalPercent);
        if (gpu?.UtilizationPercent is { } g) GpuHistory.Add((float)g);
        if (memory is not null) MemoryHistory.Add((float)memory.UsedPercent);
        if (network is not null)
        {
            NetReceiveHistory.Add((float)network.ReceiveBytesPerSec);
            NetSendHistory.Add((float)network.SendBytesPerSec);
        }
        if (disk is not null) DiskHistory.Add((float)disk.ActivePercent);

        return new SensorSnapshot(
            DateTime.Now, Interlocked.Increment(ref _sequence), cpu, memory, gpu, network, disk, processes,
            TimeSpan.FromMilliseconds(Environment.TickCount64), timings);
    }

    private void Publish(SensorSnapshot snapshot)
    {
        var handlers = SnapshotReady;
        if (handlers is null) return;
        foreach (Action<SensorSnapshot> handler in handlers.GetInvocationList())
        {
            try { handler(snapshot); }
            catch (Exception ex) { Log.Error("Sensor subscriber failed", ex); }
        }
    }

    /// <summary>Human-readable dump for the control pipe ("sensors" command).</summary>
    public string Describe()
    {
        var s = _latest;
        var sb = new StringBuilder();
        var m = Machine;
        sb.AppendLine($"machine: {m.CpuName} | {m.PhysicalCores} cores ({m.PerformanceCores}P+{m.EfficiencyCores}E) {m.LogicalProcessors} threads | base {m.BaseClockMHz} MHz | {m.GpuStatus}");
        if (s is null) return sb.AppendLine("no sample yet").ToString();

        sb.AppendLine($"#{s.Sequence} {s.Timestamp:HH:mm:ss} uptime={Format.Uptime(s.Uptime)} metric={CpuMetric}");
        if (s.Cpu is { } c)
        {
            sb.AppendLine($"cpu: total={c.TotalPercent:0.0}% utility={c.UtilityPercent:0.0}% time={c.TimePercent:0.0}% " +
                          $"P={c.PerformanceCoresPercent:0.0}% E={c.EfficiencyCoresPercent:0.0}% freq={c.FrequencyMHz:0} MHz");
            sb.AppendLine("     per-thread: " + string.Join(" ", c.PerLogicalPercent.Select(v => double.IsNaN(v) ? "-" : v.ToString("0"))));
        }
        if (s.Memory is { } mem)
            sb.AppendLine($"ram: {Format.Bytes(mem.UsedBytes)} / {Format.Bytes(mem.TotalBytes)} ({mem.UsedPercent:0.0}%) commit {Format.Bytes(mem.CommitBytes)} / {Format.Bytes(mem.CommitLimitBytes)} cache {Format.Bytes(mem.CacheBytes)}");
        if (s.Gpu is { } g)
            sb.AppendLine($"gpu: {g.Name} util={g.UtilizationPercent:0.0}% ({g.BusiestEngine}) " +
                          $"vram={Format.Bytes(g.DedicatedUsedBytes ?? 0)} / {Format.Bytes(g.DedicatedTotalBytes ?? 0)} temp={g.TemperatureC:0} C " +
                          $"power={g.PowerPercent:0.0}% fan={g.FanRpm:0} rpm core={g.CoreClockMHz:0} MHz mem={g.MemoryClockMHz:0} MHz engines={_gpu.LastInstanceCount}");
        if (s.Network is { } n)
            sb.AppendLine($"net: down {Format.Rate(n.ReceiveBytesPerSec)} up {Format.Rate(n.SendBytesPerSec)} [{n.AdapterSummary}]");
        if (s.Disk is { } d)
            sb.AppendLine($"disk: read {Format.Rate(d.ReadBytesPerSec)} write {Format.Rate(d.WriteBytesPerSec)} active {d.ActivePercent:0.0}%");
        if (s.Processes is { } p)
        {
            sb.AppendLine($"processes ({p.ProcessCount}): top cpu " + string.Join(", ", p.TopCpu.Select(x => $"{x.Name}x{x.Count} {x.CpuPercent:0.0}%")));
            sb.AppendLine("           top ram " + string.Join(", ", p.TopMemory.Select(x => $"{x.Name}x{x.Count} {Format.Bytes(x.PrivateWorkingSetBytes)}")));
        }
        var t = s.Timings;
        sb.AppendLine($"timings ms: pdh={t.Pdh:0.00} gpu={t.Gpu:0.00} mem={t.Memory:0.00} net={t.Network:0.00} proc={t.Processes:0.00} total={t.Total:0.00}");
        return sb.ToString();
    }

    public void Dispose()
    {
        _stopping = true;
        _signal.Set();
        if (_thread.IsAlive) _thread.Join(TimeSpan.FromSeconds(3));
        _gpu.Dispose();
        _network.Dispose();
        _pdh.Dispose();
    }

    private sealed class Demand(SensorService owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) Interlocked.Decrement(ref owner._processDemand);
        }
    }
}
