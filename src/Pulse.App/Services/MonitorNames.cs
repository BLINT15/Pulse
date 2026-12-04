using System.Runtime.InteropServices;
using Pulse.Core;

namespace Pulse.App.Services;

/// <summary>
/// The monitors' own names (from their EDID, e.g. "Q70A") for the GDI device names Pulse works
/// with ("DISPLAY1"), as Windows Settings > Display shows them.
/// </summary>
internal static unsafe partial class MonitorNames
{
    private const uint QDC_ONLY_ACTIVE_PATHS = 2;
    private const int GET_SOURCE_NAME = 1;
    private const int GET_TARGET_NAME = 2;

    /// <summary>"DISPLAY1" → "Q70A" for every active monitor that reports a name.</summary>
    public static IReadOnlyDictionary<string, string> Read()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint pathCount, out uint modeCount) != 0) return names;
            var paths = new PathInfo[pathCount];
            var modes = new byte[Math.Max(1, modeCount) * 64]; // DISPLAYCONFIG_MODE_INFO, not needed beyond the call
            fixed (PathInfo* p = paths)
            fixed (byte* m = modes)
            {
                if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, p, ref modeCount, m, 0) != 0) return names;
            }

            foreach (var path in paths.AsSpan(0, (int)pathCount))
            {
                var source = new SourceName { Header = new Header { Type = GET_SOURCE_NAME, Size = (uint)sizeof(SourceName), AdapterId = path.SourceAdapter, Id = path.SourceId } };
                if (DisplayConfigGetDeviceInfo(&source.Header) != 0) continue;
                var target = new TargetName { Header = new Header { Type = GET_TARGET_NAME, Size = (uint)sizeof(TargetName), AdapterId = path.TargetAdapter, Id = path.TargetId } };
                if (DisplayConfigGetDeviceInfo(&target.Header) != 0) continue;

                string gdi = new string(source.GdiDeviceName).TrimEnd('\0');
                string friendly = new string(target.FriendlyName).TrimEnd('\0');
                if (gdi.StartsWith(@"\\.\", StringComparison.Ordinal)) gdi = gdi[4..];
                if (gdi.Length > 0 && friendly.Length > 0) names.TryAdd(gdi, friendly);
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Monitor names unavailable: {ex.Message}");
        }
        return names;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint Low;
        public int High;
    }

    /// <summary>DISPLAYCONFIG_PATH_INFO (72 bytes).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct PathInfo
    {
        public Luid SourceAdapter;
        public uint SourceId;
        public uint SourceModeIndex;
        public uint SourceStatus;
        public Luid TargetAdapter;
        public uint TargetId;
        public uint TargetModeIndex;
        public uint OutputTechnology;
        public uint Rotation;
        public uint Scaling;
        public uint RefreshNumerator;
        public uint RefreshDenominator;
        public uint ScanLineOrdering;
        public int TargetAvailable;
        public uint TargetStatus;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public int Type;
        public uint Size;
        public Luid AdapterId;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SourceName
    {
        public Header Header;
        public fixed char GdiDeviceName[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TargetName
    {
        public Header Header;
        public uint Flags;
        public uint OutputTechnology;
        public ushort EdidManufactureId;
        public ushort EdidProductCodeId;
        public uint ConnectorInstance;
        public fixed char FriendlyName[64];
        public fixed char DevicePath[128];
    }

    [LibraryImport("user32.dll")]
    private static partial int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);

    [LibraryImport("user32.dll")]
    private static partial int QueryDisplayConfig(uint flags, ref uint pathCount, PathInfo* paths, ref uint modeCount, byte* modes, nint topologyId);

    [LibraryImport("user32.dll")]
    private static partial int DisplayConfigGetDeviceInfo(Header* packet);
}
