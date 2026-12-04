using Pulse.Taskbar.Interop;
using Pulse.Taskbar.Layout;

namespace Pulse.Taskbar.Discovery;

/// <summary>One taskbar window (primary or secondary) and the monitor it sits on.</summary>
public sealed record TaskbarInfo(
    nint Hwnd,
    bool IsPrimary,
    RectPx Bounds,
    nint Monitor,
    string MonitorName,
    RectPx MonitorBounds,
    uint Dpi,
    TaskbarEdge Edge)
{
    public double Scale => Dpi / 96.0;
    public int ScalePercent => (int)Math.Round(Dpi * 100 / 96.0);
}

public static class TaskbarFinder
{
    public const string PrimaryClass = "Shell_TrayWnd";
    public const string SecondaryClass = "Shell_SecondaryTrayWnd";

    /// <summary>All visible taskbars, primary first, then left-to-right by monitor.</summary>
    public static List<TaskbarInfo> FindAll()
    {
        var result = new List<TaskbarInfo>(4);
        foreach (var hwnd in Native.TopLevelWindows())
        {
            var cls = Native.ClassOf(hwnd);
            bool primaryClass = cls == PrimaryClass;
            if (!primaryClass && cls != SecondaryClass) continue;
            if (!Native.IsWindowVisible(hwnd) || !Native.TryGetRect(hwnd, out var bounds) || bounds.IsEmpty) continue;

            var monitor = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
            var (monBounds, _, monName) = Native.MonitorInfo(monitor);
            uint dpi = Native.GetDpiForWindow(hwnd);
            if (dpi == 0) dpi = 96;

            result.Add(new TaskbarInfo(hwnd, primaryClass, bounds, monitor, monName, monBounds, dpi, DetectEdge(bounds, monBounds)));
        }

        return result
            .OrderByDescending(t => t.IsPrimary)
            .ThenBy(t => t.MonitorBounds.Left)
            .ThenBy(t => t.MonitorBounds.Top)
            .ToList();
    }

    /// <summary>Edge from geometry; works for auto-hidden taskbars too (they keep their thickness).</summary>
    public static TaskbarEdge DetectEdge(RectPx taskbar, RectPx monitor)
    {
        if (taskbar.Width >= taskbar.Height)
            return taskbar.CenterY < monitor.CenterY ? TaskbarEdge.Top : TaskbarEdge.Bottom;
        return taskbar.CenterX < monitor.CenterX ? TaskbarEdge.Left : TaskbarEdge.Right;
    }
}
