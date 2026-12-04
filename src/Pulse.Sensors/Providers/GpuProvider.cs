using System.Diagnostics;
using Pulse.Core;
using Pulse.Sensors.Interop;
using Pulse.Sensors.Model;

namespace Pulse.Sensors.Providers;

/// <summary>
/// GPU load like Task Manager (PDH "GPU Engine" counters, busiest engine) plus NVIDIA details
/// (VRAM size, temperature, power, clocks, fan) from NVML when available.
/// </summary>
internal sealed class GpuProvider : IDisposable
{
    // Wildcard instances (one per process per engine: ~700 here) are only expanded when the
    // query is built, so new processes appear only after a rebuild. We rebuild periodically
    // and swap in the new query one tick later, once its rate counters have a baseline.
    private static readonly TimeSpan RebuildInterval = TimeSpan.FromSeconds(30);

    private readonly Nvml? _nvml;
    private readonly GpuEngineAggregator _engines = new();
    private readonly Dictionary<ulong, double> _dedicated = new();
    private readonly PdhItemVisitor _engineVisitor;
    private readonly PdhItemVisitor _memoryVisitor;
    private EngineQuery? _current;
    private EngineQuery? _next;
    private long _builtAt;

    public GpuProvider()
    {
        _engineVisitor = _engines.Add;
        _memoryVisitor = VisitDedicated;
        _nvml = Nvml.TryOpen(out var error);
        NvmlStatus = _nvml is null ? $"NVML unavailable: {error}" : $"NVML ok: {_nvml.DeviceName}";
        _current = EngineQuery.TryCreate();
        _builtAt = Stopwatch.GetTimestamp();
    }

    public string NvmlStatus { get; }
    public string? Name => _nvml?.DeviceName;
    public int LastInstanceCount => _engines.InstanceCount;

    public GpuReading? Read()
    {
        // Swap in the warmed-up query, or start warming a new one.
        if (_next is not null)
        {
            _current?.Dispose();
            _current = _next;
            _next = null;
            _builtAt = Stopwatch.GetTimestamp();
        }
        else if (Stopwatch.GetElapsedTime(_builtAt) >= RebuildInterval)
        {
            _next = EngineQuery.TryCreate();
            _next?.Query.Collect();
        }

        double? utilization = null;
        string? engine = null;
        ulong? dedicatedUsed = null;

        if (_current is { } q && q.Query.Collect())
        {
            _engines.Reset();
            _dedicated.Clear();
            q.Query.ReadArray(q.Engines, _engineVisitor);
            q.Query.ReadArray(q.Dedicated, _memoryVisitor);

            // The real GPU is the adapter with the most dedicated memory in use (here the RTX 4090;
            // the other adapter is a virtual display driver with 0 bytes).
            if (_dedicated.Count > 0)
            {
                var (luid, bytes) = _dedicated.MaxBy(kv => kv.Value);
                dedicatedUsed = (ulong)bytes;
                if (_engines.BusiestFor(luid) is { } busiest)
                {
                    utilization = busiest.Percent;
                    engine = busiest.Engine;
                }
            }
        }

        var nv = _nvml?.Read();
        if (utilization is null && dedicatedUsed is null && nv is null) return null;

        return new GpuReading(
            Name: _nvml?.DeviceName ?? "GPU",
            UtilizationPercent: utilization ?? nv?.UtilizationPercent,
            BusiestEngine: engine,
            DedicatedUsedBytes: dedicatedUsed ?? nv?.MemoryUsedBytes,
            DedicatedTotalBytes: nv?.MemoryTotalBytes,
            TemperatureC: nv?.TemperatureC,
            PowerWatts: nv?.PowerWatts,
            PowerLimitWatts: nv?.PowerLimitWatts,
            FanPercent: nv?.FanPercent,
            CoreClockMHz: nv?.CoreClockMHz,
            MemoryClockMHz: nv?.MemoryClockMHz,
            NvmlUtilizationPercent: nv?.UtilizationPercent);
    }

    private void VisitDedicated(ReadOnlySpan<char> name, double value)
    {
        if (GpuEngineAggregator.TryParseLuid(name, out ulong luid, out _))
            _dedicated[luid] = _dedicated.TryGetValue(luid, out var v) ? v + value : value;
    }

    public void Dispose()
    {
        _current?.Dispose();
        _next?.Dispose();
        _nvml?.Dispose();
    }

    private sealed class EngineQuery : IDisposable
    {
        private EngineQuery(PdhQuery query, nint engines, nint dedicated)
        {
            Query = query;
            Engines = engines;
            Dedicated = dedicated;
        }

        public PdhQuery Query { get; }
        public nint Engines { get; }
        public nint Dedicated { get; }

        public static EngineQuery? TryCreate()
        {
            try
            {
                var q = new PdhQuery();
                var engines = q.TryAdd(@"\GPU Engine(*)\Utilization Percentage");
                var dedicated = q.TryAdd(@"\GPU Adapter Memory(*)\Dedicated Usage");
                if (engines == 0 && dedicated == 0)
                {
                    q.Dispose();
                    return null;
                }
                return new EngineQuery(q, engines, dedicated);
            }
            catch (Exception ex)
            {
                Log.Warn($"GPU counters unavailable: {ex.Message}");
                return null;
            }
        }

        public void Dispose() => Query.Dispose();
    }
}
