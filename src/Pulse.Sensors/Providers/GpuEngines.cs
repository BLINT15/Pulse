using System.Globalization;

namespace Pulse.Sensors.Providers;

internal readonly record struct EngineKey(ulong Luid, int Physical, int Engine);

/// <summary>
/// Turns per-process "GPU Engine" counter instances into per-adapter utilization the way Task
/// Manager does: sum every process per engine, then take the busiest engine of the adapter.
/// Instance format: pid_10568_luid_0x00000000_0x00011B8F_phys_0_eng_0_engtype_3D
/// </summary>
internal sealed class GpuEngineAggregator
{
    private readonly Dictionary<EngineKey, (double Sum, string Type)> _engines = new();
    private readonly Dictionary<string, string> _types = new(StringComparer.Ordinal);

    public int InstanceCount { get; private set; }

    public void Reset()
    {
        _engines.Clear();
        InstanceCount = 0;
    }

    public void Add(ReadOnlySpan<char> instance, double value)
    {
        if (!TryParseEngine(instance, out var key, out var type)) return;
        InstanceCount++;
        var typeName = Intern(type);
        _engines[key] = _engines.TryGetValue(key, out var existing)
            ? (existing.Sum + value, typeName)
            : (value, typeName);
    }

    /// <summary>Busiest engine of one adapter (clamped to 100%), or null when the adapter has no engines.</summary>
    public (double Percent, string Engine)? BusiestFor(ulong luid)
    {
        (double Percent, string Engine)? best = null;
        foreach (var (key, (sum, type)) in _engines)
        {
            if (key.Luid != luid) continue;
            if (best is null || sum > best.Value.Percent) best = (sum, type);
        }
        return best is { } b ? (Math.Min(b.Percent, 100), b.Engine) : null;
    }

    public IEnumerable<ulong> Adapters => _engines.Keys.Select(k => k.Luid).Distinct();

    internal static bool TryParseEngine(ReadOnlySpan<char> name, out EngineKey key, out ReadOnlySpan<char> engineType)
    {
        key = default;
        engineType = default;
        if (!TryParseLuid(name, out ulong luid, out int afterLuid)) return false;
        var rest = name[afterLuid..];
        if (!TryReadIntAfter(rest, "phys_", out int phys)) return false;
        if (!TryReadIntAfter(rest, "_eng_", out int eng)) return false;
        int typeAt = rest.IndexOf("engtype_".AsSpan(), StringComparison.Ordinal);
        if (typeAt < 0) return false;
        engineType = rest[(typeAt + "engtype_".Length)..];
        key = new EngineKey(luid, phys, eng);
        return true;
    }

    /// <summary>Parses "luid_0xHHHHHHHH_0xLLLLLLLL" anywhere in the name (any hex case).</summary>
    internal static bool TryParseLuid(ReadOnlySpan<char> name, out ulong luid, out int end)
    {
        luid = 0;
        end = 0;
        int at = name.IndexOf("luid_0x".AsSpan(), StringComparison.OrdinalIgnoreCase);
        if (at < 0) return false;
        var s = name[(at + "luid_0x".Length)..];
        int sep = s.IndexOf('_');
        if (sep <= 0) return false;
        if (!uint.TryParse(s[..sep], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint high)) return false;
        s = s[(sep + 1)..];
        if (!s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return false;
        s = s[2..];
        int lowLen = 0;
        while (lowLen < s.Length && Uri.IsHexDigit(s[lowLen])) lowLen++;
        if (lowLen == 0 || !uint.TryParse(s[..lowLen], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint low)) return false;
        luid = ((ulong)high << 32) | low;
        end = name.Length - s.Length + lowLen;
        return true;
    }

    private static bool TryReadIntAfter(ReadOnlySpan<char> s, string marker, out int value)
    {
        value = 0;
        int at = s.IndexOf(marker.AsSpan(), StringComparison.Ordinal);
        if (at < 0) return false;
        var digits = s[(at + marker.Length)..];
        int len = 0;
        while (len < digits.Length && char.IsAsciiDigit(digits[len])) len++;
        return len > 0 && int.TryParse(digits[..len], out value);
    }

    private string Intern(ReadOnlySpan<char> type)
    {
        var lookup = _types.GetAlternateLookup<ReadOnlySpan<char>>();
        if (lookup.TryGetValue(type, out var existing)) return existing;
        var created = type.ToString();
        _types[created] = created;
        return created;
    }
}
