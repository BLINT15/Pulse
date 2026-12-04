namespace Pulse.Sensors.Model;

/// <summary>Kind of a logical processor on hybrid CPUs.</summary>
public enum CoreKind { Performance, Efficiency, Uniform }

public sealed record LogicalCore(int Index, int PhysicalCore, CoreKind Kind);

public sealed record CpuReading(
    double TotalPercent,
    double UtilityPercent,
    double TimePercent,
    double? PerformanceCoresPercent,
    double? EfficiencyCoresPercent,
    IReadOnlyList<double> PerLogicalPercent,
    double? FrequencyMHz);

public sealed record MemoryReading(
    ulong TotalBytes,
    ulong UsedBytes,
    ulong CommitBytes,
    ulong CommitLimitBytes,
    ulong CacheBytes)
{
    public double UsedPercent => TotalBytes == 0 ? 0 : UsedBytes * 100.0 / TotalBytes;
}

public sealed record GpuReading(
    string Name,
    double? UtilizationPercent,
    string? BusiestEngine,
    ulong? DedicatedUsedBytes,
    ulong? DedicatedTotalBytes,
    double? TemperatureC,
    double? PowerWatts,
    double? PowerLimitWatts,
    double? FanPercent,
    double? CoreClockMHz,
    double? MemoryClockMHz,
    double? NvmlUtilizationPercent);

public sealed record NetworkReading(double ReceiveBytesPerSec, double SendBytesPerSec, string AdapterSummary);

public sealed record DiskReading(double ReadBytesPerSec, double WriteBytesPerSec, double ActivePercent);

public sealed record ProcessUsage(string Name, int Count, double CpuPercent, ulong PrivateWorkingSetBytes);

public sealed record ProcessReading(IReadOnlyList<ProcessUsage> TopCpu, IReadOnlyList<ProcessUsage> TopMemory, int ProcessCount);

/// <summary>How long each provider took during the last tick (milliseconds), for diagnostics.</summary>
public sealed record SensorTimings(double Pdh, double Gpu, double Memory, double Network, double Processes, double Total);

/// <summary>One immutable sample of everything, produced once per second on the sensor thread.</summary>
public sealed record SensorSnapshot(
    DateTime Timestamp,
    long Sequence,
    CpuReading? Cpu,
    MemoryReading? Memory,
    GpuReading? Gpu,
    NetworkReading? Network,
    DiskReading? Disk,
    ProcessReading? Processes,
    TimeSpan Uptime,
    SensorTimings Timings);

/// <summary>Static machine facts gathered once at start.</summary>
public sealed record MachineInfo(
    string CpuName,
    int LogicalProcessors,
    int PhysicalCores,
    int PerformanceCores,
    int EfficiencyCores,
    IReadOnlyList<LogicalCore> Cores,
    double? BaseClockMHz,
    string? GpuName,
    string? NvmlStatus);
