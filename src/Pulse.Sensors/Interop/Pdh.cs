using System.Runtime.InteropServices;

namespace Pulse.Sensors.Interop;

[StructLayout(LayoutKind.Sequential)]
internal struct PDH_FMT_COUNTERVALUE
{
    public uint CStatus;
    private uint _padding;
    public double DoubleValue; // union; we always request PDH_FMT_DOUBLE
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct PDH_FMT_COUNTERVALUE_ITEM_W
{
    public char* szName;
    public PDH_FMT_COUNTERVALUE FmtValue;
}

internal static unsafe partial class PdhNative
{
    public const uint PDH_FMT_DOUBLE = 0x00000200;
    public const uint PDH_FMT_NOCAP100 = 0x00008000;
    public const uint PDH_MORE_DATA = 0x800007D2;
    public const uint PDH_CSTATUS_VALID_DATA = 0;
    public const uint PDH_CSTATUS_NEW_DATA = 1;

    [LibraryImport("pdh.dll", EntryPoint = "PdhOpenQueryW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint PdhOpenQuery(string? szDataSource, nint dwUserData, out nint phQuery);

    [LibraryImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint PdhAddEnglishCounter(nint hQuery, string szFullCounterPath, nint dwUserData, out nint phCounter);

    [LibraryImport("pdh.dll")]
    public static partial uint PdhCollectQueryData(nint hQuery);

    [LibraryImport("pdh.dll")]
    public static partial uint PdhGetFormattedCounterValue(nint hCounter, uint dwFormat, out uint lpdwType, out PDH_FMT_COUNTERVALUE pValue);

    [LibraryImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")]
    public static partial uint PdhGetFormattedCounterArray(nint hCounter, uint dwFormat, ref uint lpdwBufferSize, out uint lpdwItemCount, void* itemBuffer);

    [LibraryImport("pdh.dll")]
    public static partial uint PdhCloseQuery(nint hQuery);
}

/// <summary>Receives one wildcard counter instance without allocating a string for its name.</summary>
public delegate void PdhItemVisitor(ReadOnlySpan<char> instanceName, double value);

/// <summary>
/// Thin wrapper over one PDH query. Not thread-safe: owned by the sensor thread.
/// Rate counters need two collections before they report values.
/// </summary>
public sealed unsafe class PdhQuery : IDisposable
{
    private const uint Format = PdhNative.PDH_FMT_DOUBLE | PdhNative.PDH_FMT_NOCAP100;
    private nint _query;
    private byte[] _arrayBuffer = new byte[256 * 1024];

    public PdhQuery()
    {
        uint status = PdhNative.PdhOpenQuery(null, 0, out _query);
        if (status != 0) throw new InvalidOperationException($"PdhOpenQuery failed: 0x{status:X8}");
    }

    /// <summary>Adds a counter by its English (locale-independent) path. Returns 0 when unavailable.</summary>
    public nint TryAdd(string englishPath)
    {
        return PdhNative.PdhAddEnglishCounter(_query, englishPath, 0, out var counter) == 0 ? counter : 0;
    }

    public bool Collect() => _query != 0 && PdhNative.PdhCollectQueryData(_query) == 0;

    public double? Read(nint counter)
    {
        if (counter == 0) return null;
        if (PdhNative.PdhGetFormattedCounterValue(counter, Format, out _, out var value) != 0) return null;
        return value.CStatus is PdhNative.PDH_CSTATUS_VALID_DATA or PdhNative.PDH_CSTATUS_NEW_DATA
            ? value.DoubleValue
            : null;
    }

    /// <summary>Visits every instance of a wildcard counter. Returns the instance count, or -1 on failure.</summary>
    public int ReadArray(nint counter, PdhItemVisitor visitor)
    {
        if (counter == 0) return -1;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            uint size = (uint)_arrayBuffer.Length;
            uint count;
            uint status;
            fixed (byte* buffer = _arrayBuffer)
            {
                status = PdhNative.PdhGetFormattedCounterArray(counter, Format, ref size, out count, buffer);
                if (status == 0)
                {
                    var items = (PDH_FMT_COUNTERVALUE_ITEM_W*)buffer;
                    for (int i = 0; i < count; i++)
                    {
                        var item = items[i];
                        if (item.FmtValue.CStatus is not (PdhNative.PDH_CSTATUS_VALID_DATA or PdhNative.PDH_CSTATUS_NEW_DATA)) continue;
                        var name = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(item.szName);
                        visitor(name, item.FmtValue.DoubleValue);
                    }
                    return (int)count;
                }
            }

            if (status != PdhNative.PDH_MORE_DATA) return -1;
            _arrayBuffer = new byte[Math.Max(size + 4096, _arrayBuffer.Length * 2)];
        }
        return -1;
    }

    public void Dispose()
    {
        if (_query != 0) PdhNative.PdhCloseQuery(_query);
        _query = 0;
    }
}
