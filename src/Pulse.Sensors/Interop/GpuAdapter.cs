using System.Runtime.InteropServices;

namespace Pulse.Sensors.Interop;

/// <summary>
/// A GPU through the D3DKMT kernel thunks in gdi32, where Task Manager reads its GPU temperature:
/// name, dedicated memory size, temperature, power (percent of the board limit), fan speed and
/// clocks. Vendor-neutral (WDDM 2.4+) and cheap: unlike NVML (~20 MB that never unloads),
/// no driver library is loaded into the process. Values the driver does not report are null.
/// </summary>
internal sealed unsafe partial class GpuAdapter : IDisposable
{
    private const int KMTQAITYPE_GETSEGMENTSIZE = 3;
    private const int KMTQAITYPE_ADAPTERREGISTRYINFO = 8;
    private const int KMTQAITYPE_NODEPERFDATA = 61;
    private const int KMTQAITYPE_ADAPTERPERFDATA = 62;
    private const int KMTQAITYPE_ADAPTERPERFDATA_CAPS = 63;
    private const int KMTQAITYPE_DRIVER_DESCRIPTION = 65;
    private const int KMTQAITYPE_DRIVER_DESCRIPTION_RENDER = 66;

    private uint _handle;

    private GpuAdapter(uint handle, ulong dedicatedBytes)
    {
        _handle = handle;
        DedicatedBytes = dedicatedBytes;

        Name = ReadName();

        var caps = new AdapterPerfCaps();
        if (Query(KMTQAITYPE_ADAPTERPERFDATA_CAPS, &caps, sizeof(AdapterPerfCaps)))
        {
            MaxFanRpm = caps.MaxFanRPM;
            if (caps.TemperatureMax > 0) MaxTemperatureC = caps.TemperatureMax / 10.0;
        }
    }

    public string? Name { get; }
    public ulong DedicatedBytes { get; }
    public uint MaxFanRpm { get; }
    public double? MaxTemperatureC { get; }

    /// <summary>
    /// The adapter with the most dedicated memory: the discrete GPU (virtual display drivers and
    /// the basic render driver have none). Null with a reason when there is no such adapter.
    /// </summary>
    public static GpuAdapter? OpenDiscrete(out string? error)
    {
        error = null;
        try
        {
            var enumerate = new EnumAdapters2();
            if (D3DKMTEnumAdapters2(&enumerate) != 0 || enumerate.NumAdapters == 0)
            {
                error = "no adapters";
                return null;
            }
            var adapters = new AdapterInfo[enumerate.NumAdapters];
            fixed (AdapterInfo* list = adapters)
            {
                enumerate.Adapters = list;
                if (D3DKMTEnumAdapters2(&enumerate) != 0)
                {
                    error = "adapter enumeration failed";
                    return null;
                }
            }

            uint best = 0;
            ulong bestBytes = 0;
            for (int i = 0; i < enumerate.NumAdapters; i++)
            {
                uint handle = adapters[i].Handle;
                var size = new SegmentSize();
                ulong bytes = Query(handle, KMTQAITYPE_GETSEGMENTSIZE, &size, sizeof(SegmentSize)) ? size.Dedicated : 0;
                if (bytes > bestBytes)
                {
                    if (best != 0) Close(best);
                    best = handle;
                    bestBytes = bytes;
                }
                else
                {
                    Close(handle);
                }
            }

            if (best == 0)
            {
                error = "no adapter with dedicated memory";
                return null;
            }
            return new GpuAdapter(best, bestBytes);
        }
        catch (Exception ex) // gdi32 without the D3DKMT exports (very old Windows), or similar
        {
            error = ex.Message;
            return null;
        }
    }

    /// <summary>
    /// The GPU's own name. A display-only driver layered on it (a virtual monitor driver, here
    /// "Meta Virtual Monitor") has its own description, so the render adapter's comes first.
    /// </summary>
    private string? ReadName()
    {
        var description = new DriverDescription();
        foreach (int type in new[] { KMTQAITYPE_DRIVER_DESCRIPTION_RENDER, KMTQAITYPE_DRIVER_DESCRIPTION })
        {
            if (Query(type, &description, sizeof(DriverDescription)))
            {
                string name = new string(description.Text).TrimEnd('\0').Trim();
                if (name.Length > 0) return name;
            }
        }
        var registry = new RegistryInfo();
        if (Query(KMTQAITYPE_ADAPTERREGISTRYINFO, &registry, sizeof(RegistryInfo)))
        {
            string name = new string(registry.AdapterString).TrimEnd('\0').Trim();
            if (name.Length > 0) return name;
        }
        return null;
    }

    public GpuAdapterReading Read()
    {
        var reading = new GpuAdapterReading();
        var perf = new AdapterPerf();
        if (Query(KMTQAITYPE_ADAPTERPERFDATA, &perf, sizeof(AdapterPerf)))
        {
            if (perf.Temperature > 0) reading.TemperatureC = perf.Temperature / 10.0;
            if (perf.Power > 0) reading.PowerPercent = perf.Power / 10.0;
            // 0 rpm means "stopped" only when the driver reports fans at all.
            if (MaxFanRpm > 0) reading.FanRpm = perf.FanRPM;
            if (perf.MemoryFrequency > 0) reading.MemoryClockMHz = perf.MemoryFrequency / 1e6;
        }
        var node = new NodePerf { NodeOrdinal = 0 }; // node 0: the 3D engine
        if (Query(KMTQAITYPE_NODEPERFDATA, &node, sizeof(NodePerf)) && node.Frequency > 0)
            reading.CoreClockMHz = node.Frequency / 1e6;
        return reading;
    }

    private bool Query(int type, void* data, int size) => _handle != 0 && Query(_handle, type, data, size);

    private static bool Query(uint handle, int type, void* data, int size)
    {
        var query = new QueryAdapterInfo { Adapter = handle, Type = type, Data = data, Size = (uint)size };
        return D3DKMTQueryAdapterInfo(&query) == 0;
    }

    private static void Close(uint handle)
    {
        var close = new CloseAdapter { Adapter = handle };
        D3DKMTCloseAdapter(&close);
    }

    public void Dispose()
    {
        if (_handle == 0) return;
        Close(_handle);
        _handle = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterInfo
    {
        public uint Handle;
        public uint LuidLow;
        public int LuidHigh;
        public uint NumOfSources;
        public int PrecisePresentRegionsPreferred;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EnumAdapters2
    {
        public uint NumAdapters;
        public AdapterInfo* Adapters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueryAdapterInfo
    {
        public uint Adapter;
        public int Type;
        public void* Data;
        public uint Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CloseAdapter
    {
        public uint Adapter;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SegmentSize
    {
        public ulong Dedicated;
        public ulong DedicatedSystem;
        public ulong SharedSystem;
    }

    /// <summary>D3DKMT_ADAPTERREGISTRYINFO: four MAX_PATH strings.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct RegistryInfo
    {
        public fixed char AdapterString[260];
        public fixed char BiosString[260];
        public fixed char DacType[260];
        public fixed char ChipType[260];
    }

    /// <summary>D3DKMT_DRIVER_DESCRIPTION.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct DriverDescription
    {
        public fixed char Text[4096];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterPerf
    {
        public uint PhysicalAdapterIndex;
        public ulong MemoryFrequency;      // Hz
        public ulong MaxMemoryFrequency;
        public ulong MaxMemoryFrequencyOC;
        public ulong MemoryBandwidth;
        public ulong PCIEBandwidth;
        public uint FanRPM;
        public uint Power;                 // tenths of a percent of the board limit
        public uint Temperature;           // tenths of a degree Celsius
        public byte PowerStateOverride;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterPerfCaps
    {
        public uint PhysicalAdapterIndex;
        public ulong MaxMemoryBandwidth;
        public ulong MaxPCIEBandwidth;
        public uint MaxFanRPM;
        public uint TemperatureMax;        // tenths of a degree Celsius
        public uint TemperatureWarning;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NodePerf
    {
        public uint NodeOrdinal;
        public uint PhysicalAdapterIndex;
        public ulong Frequency;            // Hz
        public ulong MaxFrequency;
        public ulong MaxFrequencyOC;
        public uint Voltage;
        public uint VoltageMax;
        public uint VoltageMaxOC;
        public ulong MaxTransitionLatency;
    }

    [LibraryImport("gdi32.dll")]
    private static partial int D3DKMTEnumAdapters2(EnumAdapters2* enumerate);

    [LibraryImport("gdi32.dll")]
    private static partial int D3DKMTQueryAdapterInfo(QueryAdapterInfo* query);

    [LibraryImport("gdi32.dll")]
    private static partial int D3DKMTCloseAdapter(CloseAdapter* close);
}

internal sealed class GpuAdapterReading
{
    public double? TemperatureC { get; set; }
    public double? PowerPercent { get; set; }
    public double? FanRpm { get; set; }
    public double? CoreClockMHz { get; set; }
    public double? MemoryClockMHz { get; set; }
}
