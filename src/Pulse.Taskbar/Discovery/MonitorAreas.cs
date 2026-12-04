using System.Runtime.InteropServices;
using Pulse.Taskbar.Interop;
using Pulse.Taskbar.Layout;

namespace Pulse.Taskbar.Discovery;

/// <summary>Monitor geometry lookups in physical pixels (callers must be per-monitor DPI aware).</summary>
public static partial class MonitorAreas
{
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    public sealed record MonitorArea(RectPx Bounds, RectPx WorkArea, uint Dpi, string Name)
    {
        public double Scale => Dpi / 96.0;
    }

    public static MonitorArea FromRect(RectPx rect)
    {
        var r = new RECT { Left = rect.Left, Top = rect.Top, Right = rect.Right, Bottom = rect.Bottom };
        nint monitor = MonitorFromRect(ref r, MONITOR_DEFAULTTONEAREST);
        var mi = new MONITORINFOEXW { cbSize = Marshal.SizeOf<MONITORINFOEXW>() };
        Native.GetMonitorInfo(monitor, ref mi);
        uint dpi = GetDpiForMonitor(monitor, 0, out uint dx, out _) == 0 ? dx : 96;
        var (bounds, _, name) = Native.MonitorInfo(monitor);
        var work = new RectPx(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom);
        return new MonitorArea(bounds, work, dpi, name);
    }

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromRect(ref RECT lprc, uint dwFlags);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(nint hmonitor, int dpiType, out uint dpiX, out uint dpiY);
}
