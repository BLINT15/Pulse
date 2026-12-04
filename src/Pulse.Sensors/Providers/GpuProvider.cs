using System.Diagnostics;
using Pulse.Core;
using Pulse.Sensors.Interop;
using Pulse.Sensors.Model;

namespace Pulse.Sensors.Providers;

/// <summary>
/// GPU load like Task Manager (PDH "GPU Engine" counters, busiest engine) plus the details
/// Task Manager shows (temperature, power, clocks, fan, VRAM size) from D3DKMT, read only while
/// someone shows them.
/// </summary>
internal sealed class GpuProvider : IDisposable
{
    // Wildcard instances (one per process per engine: ~700 here) are only expanded when the
    // query is built, so new processes appear only after a rebuild. We rebuild periodically
    // and swap in the new query one tick later, once its rate counters have a baseline.
    private static readonly TimeSpan RebuildInterval = TimeSpan.FromSeconds(30);

    private readonly GpuEngineAggregator _engines = new();
    private readonly Dictionary<ulong, double> _dedicated = new();
    private readonly PdhItemVisitor _engineVisitor;
    private readonly PdhItemVisitor _memoryVisitor;
    private readonly GpuAdapter? _adapter;
    private EngineQuery? _current;
    private EngineQuery? _next;
    private long _builtAt;

    public GpuProvider()
    {
        _engineVisitor = _engines.Add;
        _memoryVisitor = VisitDedicated;
        _adapter = GpuAdapter.OpenDiscrete(out var error);
        Name = _adapter?.Name;
        Status = _adapter is null
            ? $"GPU details unavailable: {error}"
            : $"GPU details: {_adapter.Name ?? "unnamed adapter"}, {_adapter.DedicatedBytes / (1024 * 1024)} MB dedicated (D3DKMT)";
        _current = EngineQuery.TryCreate();
        _builtAt = Stopwatch.GetTimestamp();
    }

    public string Status { get; }
    public string? Name { get; }
    public int LastInstanceCount => _engines.InstanceCount;

    /// <param name="details">True while someone shows the temperature, power, clocks and fan.</param>
    public GpuReading? Read(bool details)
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

        if (utilization is null && dedicatedUsed is null) return null;
        var more = details ? _adapter?.Read() : null;

        return new GpuReading(
            Name: Name ?? "GPU",
            UtilizationPercent: utilization,
            BusiestEngine: engine,
            DedicatedUsedBytes: dedicatedUsed,
            DedicatedTotalBytes: _adapter?.DedicatedBytes,
            TemperatureC: more?.TemperatureC,
            PowerPercent: more?.PowerPercent,
            FanRpm: more?.FanRpm,
            CoreClockMHz: more?.CoreClockMHz,
            MemoryClockMHz: more?.MemoryClockMHz);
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
        _adapter?.Dispose();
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
