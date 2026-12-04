using System.Runtime.InteropServices;
using System.Text;

namespace Pulse.Sensors.Interop;

/// <summary>
/// Minimal NVIDIA Management Library binding, loaded dynamically so machines without an
/// NVIDIA driver simply report "no NVML". Works without admin rights (verified 2026-12-04).
/// </summary>
internal sealed unsafe class Nvml : IDisposable
{
    private const int Success = 0;
    private const int TemperatureGpu = 0;
    private const int ClockGraphics = 0;
    private const int ClockMemory = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Utilization { public uint Gpu; public uint Memory; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryInfo { public ulong Total; public ulong Free; public ulong Used; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TemperatureV1 { public uint Version; public int SensorType; public int Temperature; }

    private readonly nint _lib;
    private readonly delegate* unmanaged<int> _shutdown;
    private readonly delegate* unmanaged<nint, Utilization*, int> _getUtilization;
    private readonly delegate* unmanaged<nint, MemoryInfo*, int> _getMemory;
    private readonly delegate* unmanaged<nint, int, uint*, int> _getTemperature;
    private readonly delegate* unmanaged<nint, TemperatureV1*, int> _getTemperatureV;
    private readonly delegate* unmanaged<nint, uint*, int> _getPower;
    private readonly delegate* unmanaged<nint, uint*, int> _getPowerLimit;
    private readonly delegate* unmanaged<nint, uint*, int> _getFan;
    private readonly delegate* unmanaged<nint, int, uint*, int> _getClock;
    private readonly nint _device;

    private Nvml(nint lib, nint device, string name)
    {
        _lib = lib;
        _device = device;
        DeviceName = name;
        _shutdown = (delegate* unmanaged<int>)Export("nvmlShutdown");
        _getUtilization = (delegate* unmanaged<nint, Utilization*, int>)Export("nvmlDeviceGetUtilizationRates");
        _getMemory = (delegate* unmanaged<nint, MemoryInfo*, int>)Export("nvmlDeviceGetMemoryInfo");
        _getTemperature = (delegate* unmanaged<nint, int, uint*, int>)Export("nvmlDeviceGetTemperature");
        _getTemperatureV = (delegate* unmanaged<nint, TemperatureV1*, int>)Export("nvmlDeviceGetTemperatureV");
        _getPower = (delegate* unmanaged<nint, uint*, int>)Export("nvmlDeviceGetPowerUsage");
        _getPowerLimit = (delegate* unmanaged<nint, uint*, int>)Export("nvmlDeviceGetEnforcedPowerLimit");
        _getFan = (delegate* unmanaged<nint, uint*, int>)Export("nvmlDeviceGetFanSpeed");
        _getClock = (delegate* unmanaged<nint, int, uint*, int>)Export("nvmlDeviceGetClockInfo");
    }

    public string DeviceName { get; }

    public static Nvml? TryOpen(out string? error)
    {
        error = null;
        if (!NativeLibrary.TryLoad("nvml.dll", typeof(Nvml).Assembly, DllImportSearchPath.System32, out var lib))
        {
            error = "nvml.dll not found";
            return null;
        }

        try
        {
            var init = (delegate* unmanaged<int>)Get(lib, "nvmlInit_v2");
            var count = (delegate* unmanaged<uint*, int>)Get(lib, "nvmlDeviceGetCount_v2");
            var byIndex = (delegate* unmanaged<uint, nint*, int>)Get(lib, "nvmlDeviceGetHandleByIndex_v2");
            var getName = (delegate* unmanaged<nint, byte*, uint, int>)Get(lib, "nvmlDeviceGetName");
            if (init == null || count == null || byIndex == null)
            {
                error = "nvml.dll is missing required exports";
                NativeLibrary.Free(lib);
                return null;
            }

            int rc = init();
            if (rc != Success)
            {
                error = $"nvmlInit_v2 returned {rc}";
                NativeLibrary.Free(lib);
                return null;
            }

            uint n = 0;
            nint device = 0;
            if (count(&n) != Success || n == 0 || byIndex(0, &device) != Success)
            {
                error = "no NVIDIA device";
                NativeLibrary.Free(lib);
                return null;
            }

            string name = "NVIDIA GPU";
            if (getName != null)
            {
                byte* buf = stackalloc byte[96];
                if (getName(device, buf, 96) == Success)
                    name = Encoding.UTF8.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(buf));
            }
            return new Nvml(lib, device, name);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            NativeLibrary.Free(lib);
            return null;
        }
    }

    public NvmlReading Read()
    {
        var r = new NvmlReading();
        Utilization util;
        if (_getUtilization != null && _getUtilization(_device, &util) == Success) r.UtilizationPercent = util.Gpu;
        MemoryInfo mem;
        if (_getMemory != null && _getMemory(_device, &mem) == Success)
        {
            r.MemoryTotalBytes = mem.Total;
            r.MemoryUsedBytes = mem.Used;
        }
        r.TemperatureC = ReadTemperature();
        uint value;
        if (_getPower != null && _getPower(_device, &value) == Success) r.PowerWatts = value / 1000.0;
        if (_getPowerLimit != null && _getPowerLimit(_device, &value) == Success) r.PowerLimitWatts = value / 1000.0;
        if (_getFan != null && _getFan(_device, &value) == Success) r.FanPercent = value;
        if (_getClock != null && _getClock(_device, ClockGraphics, &value) == Success) r.CoreClockMHz = value;
        if (_getClock != null && _getClock(_device, ClockMemory, &value) == Success) r.MemoryClockMHz = value;
        return r;
    }

    private double? ReadTemperature()
    {
        if (_getTemperatureV != null)
        {
            var t = new TemperatureV1 { Version = (uint)sizeof(TemperatureV1) | (1u << 24), SensorType = TemperatureGpu };
            if (_getTemperatureV(_device, &t) == Success) return t.Temperature;
        }
        uint legacy;
        if (_getTemperature != null && _getTemperature(_device, TemperatureGpu, &legacy) == Success) return legacy;
        return null;
    }

    private nint Export(string name) => Get(_lib, name);

    private static nint Get(nint lib, string name) => NativeLibrary.TryGetExport(lib, name, out var p) ? p : 0;

    public void Dispose()
    {
        if (_shutdown != null) _shutdown();
        NativeLibrary.Free(_lib);
    }
}

internal sealed class NvmlReading
{
    public double? UtilizationPercent { get; set; }
    public ulong? MemoryTotalBytes { get; set; }
    public ulong? MemoryUsedBytes { get; set; }
    public double? TemperatureC { get; set; }
    public double? PowerWatts { get; set; }
    public double? PowerLimitWatts { get; set; }
    public double? FanPercent { get; set; }
    public double? CoreClockMHz { get; set; }
    public double? MemoryClockMHz { get; set; }
}
