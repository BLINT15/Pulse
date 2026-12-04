using Pulse.Sensors.Interop;
using Pulse.Sensors.Model;

namespace Pulse.Sensors.Providers;

/// <summary>Which PDH counter drives the headline CPU percentage.</summary>
public enum CpuMetric
{
    /// <summary>"% Processor Utility": frequency-aware, what Task Manager uses since Windows 8.</summary>
    Utility,

    /// <summary>"% Processor Time": classic busy-time percentage.</summary>
    Time,
}

/// <summary>CPU counters, read from the shared PDH query after each collection.</summary>
internal sealed class CpuProvider
{
    private readonly nint _utility;
    private readonly nint _time;
    private readonly nint _performance;
    private readonly nint _perCore;
    private readonly IReadOnlyList<LogicalCore> _cores;
    private readonly Dictionary<int, int> _positionByIndex;
    private readonly double[] _perCoreValues;
    private readonly double? _baseMHz;
    private readonly PdhItemVisitor _visitor;

    public CpuProvider(PdhQuery query, IReadOnlyList<LogicalCore> cores, double? baseMHz)
    {
        _cores = cores;
        _baseMHz = baseMHz;
        _positionByIndex = cores.Select((c, i) => (c.Index, i)).ToDictionary(x => x.Index, x => x.i);
        _perCoreValues = new double[cores.Count];
        _visitor = VisitPerCore;

        _utility = query.TryAdd(@"\Processor Information(_Total)\% Processor Utility");
        _time = query.TryAdd(@"\Processor Information(_Total)\% Processor Time");
        _performance = query.TryAdd(@"\Processor Information(_Total)\% Processor Performance");
        _perCore = query.TryAdd(@"\Processor Information(*)\% Processor Utility");
    }

    public CpuMetric Metric { get; set; } = CpuMetric.Utility;

    public CpuReading? Read(PdhQuery query)
    {
        double? utility = query.Read(_utility);
        double? time = query.Read(_time);
        if (utility is null && time is null) return null;

        Array.Fill(_perCoreValues, double.NaN);
        query.ReadArray(_perCore, _visitor);

        double? pAvg = Average(CoreKind.Performance);
        double? eAvg = Average(CoreKind.Efficiency);
        double? performance = query.Read(_performance);
        double? frequency = _baseMHz is { } b && performance is { } perf ? b * perf / 100.0 : null;

        double headline = Metric == CpuMetric.Utility ? utility ?? time ?? 0 : time ?? utility ?? 0;
        return new CpuReading(
            TotalPercent: Math.Clamp(headline, 0, 100),
            UtilityPercent: utility ?? double.NaN,
            TimePercent: time ?? double.NaN,
            PerformanceCoresPercent: pAvg,
            EfficiencyCoresPercent: eAvg,
            PerLogicalPercent: (double[])_perCoreValues.Clone(),
            FrequencyMHz: frequency);
    }

    private void VisitPerCore(ReadOnlySpan<char> name, double value)
    {
        if (TryParseInstance(name, out int index) && _positionByIndex.TryGetValue(index, out int position))
            _perCoreValues[position] = Math.Clamp(value, 0, 100);
    }

    private double? Average(CoreKind kind)
    {
        double sum = 0;
        int n = 0;
        for (int i = 0; i < _cores.Count; i++)
        {
            if (_cores[i].Kind != kind || double.IsNaN(_perCoreValues[i])) continue;
            sum += _perCoreValues[i];
            n++;
        }
        return n == 0 ? null : sum / n;
    }

    /// <summary>"0,12" → 12, "1,3" → 67. Totals ("_Total", "0,_Total") are rejected.</summary>
    internal static bool TryParseInstance(ReadOnlySpan<char> name, out int index)
    {
        index = 0;
        int comma = name.IndexOf(',');
        if (comma <= 0) return false;
        if (!int.TryParse(name[..comma], out int group) || !int.TryParse(name[(comma + 1)..], out int number)) return false;
        index = group * 64 + number;
        return true;
    }
}
