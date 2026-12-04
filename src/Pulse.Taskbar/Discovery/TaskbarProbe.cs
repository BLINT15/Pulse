using System.Diagnostics;
using System.Windows.Automation;
using Pulse.Taskbar.Interop;
using Pulse.Taskbar.Layout;

namespace Pulse.Taskbar.Discovery;

/// <summary>What is currently on a taskbar, measured in physical screen pixels.</summary>
public sealed record ProbeResult(
    IReadOnlyList<RectPx> Obstacles,
    RectPx? MainCluster,
    string Source,
    TimeSpan Elapsed,
    string? Error)
{
    public bool HasData => Obstacles.Count > 0;
}

/// <summary>
/// Reads the Windows 11 XAML taskbar through UI Automation. Slow and cross-process, so it is
/// only ever called from the watcher's worker threads, never from a UI thread.
/// </summary>
public static class TaskbarProbe
{
    private const string BridgeClass = "Windows.UI.Composition.DesktopWindowContentBridge";
    private const string InputSiteClass = "Windows.UI.Input.InputSite.WindowClass";
    private const string FrameId = "TaskbarFrame";
    private const string WidgetsButtonId = "WidgetsButton";

    public static ProbeResult Probe(TaskbarInfo taskbar)
    {
        var result = ProbeExplorer(taskbar);
        var foreign = ForeignWidgets(taskbar);
        if (foreign.Count == 0 || !result.HasData) return result;
        return result with { Obstacles = [.. result.Obstacles, .. foreign] };
    }

    private static ProbeResult ProbeExplorer(TaskbarInfo taskbar)
    {
        var sw = Stopwatch.StartNew();
        string? uiaError = null;
        // The very first UIA calls made in parallel from several threads sometimes fail with a
        // COMException while the client side initializes; one quick retry covers that.
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                var uia = ProbeUia(taskbar);
                if (uia is not null && uia.HasData) return uia with { Elapsed = sw.Elapsed };
                uiaError = uia?.Error ?? "UIA: TaskbarFrame not found";
                break;
            }
            catch (Exception ex)
            {
                uiaError = $"UIA (attempt {attempt}): {ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}";
                if (attempt == 1) Thread.Sleep(100);
            }
        }

        var win32 = ProbeWin32(taskbar);
        return win32 with { Elapsed = sw.Elapsed, Error = uiaError };
    }

    private static ProbeResult? ProbeUia(TaskbarInfo taskbar)
    {
        nint bridge = Native.FindWindowEx(taskbar.Hwnd, 0, BridgeClass, null);
        if (bridge == 0) return null;
        nint inputSite = Native.FindWindowEx(bridge, 0, InputSiteClass, null);

        // Start below our own child windows so UIA never has to talk to them.
        var root = AutomationElement.FromHandle(inputSite != 0 ? inputSite : bridge);

        var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.Full };
        cache.Add(AutomationElement.AutomationIdProperty);
        cache.Add(AutomationElement.BoundingRectangleProperty);

        var obstacles = new List<RectPx>(32);
        RectPx? main = null;

        using (cache.Activate())
        {
            AutomationElement? frame = null;
            foreach (AutomationElement el in root.FindAll(TreeScope.Children, Automation.ControlViewCondition))
            {
                if (el.Cached.AutomationId == FrameId) { frame = el; continue; }
                AddRect(obstacles, el.Cached.BoundingRectangle, taskbar.Bounds);
            }

            frame ??= root.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, FrameId));
            if (frame is null) return new ProbeResult([], null, "uia", TimeSpan.Zero, "UIA: TaskbarFrame not found");

            foreach (AutomationElement el in frame.FindAll(TreeScope.Children, Automation.ControlViewCondition))
            {
                var rect = AddRect(obstacles, el.Cached.BoundingRectangle, taskbar.Bounds);
                if (rect is { } r && el.Cached.AutomationId != WidgetsButtonId)
                    main = main is { } m ? m.Union(r) : r;
            }
        }

        return new ProbeResult(obstacles, main, "uia", TimeSpan.Zero, null);
    }

    /// <summary>
    /// Fallback from classic child windows. Inaccurate on Windows 11 (the XAML icons extend past
    /// the old task-list window) but better than nothing while Explorer is starting up.
    /// </summary>
    private static ProbeResult ProbeWin32(TaskbarInfo taskbar)
    {
        var obstacles = new List<RectPx>();
        RectPx? main = null;
        foreach (var child in Native.ChildWindows(taskbar.Hwnd))
        {
            var cls = Native.ClassOf(child);
            bool isMain = cls is "Start" or "MSTaskListWClass" or "MSTaskSwWClass" or "ReBarWindow32";
            bool isTray = cls is "TrayNotifyWnd";
            if (!isMain && !isTray) continue;
            if (!Native.TryGetRect(child, out var r) || r.IsEmpty || !r.Intersects(taskbar.Bounds)) continue;
            obstacles.Add(r);
            if (isMain) main = main is { } m ? m.Union(r) : r;
        }
        return new ProbeResult(obstacles, main, "win32", TimeSpan.Zero, null);
    }

    /// <summary>
    /// Widgets of other programs embedded in the taskbar, e.g. FluentFlyout's, so that ours never
    /// cover them. Such tools often make their window as wide as the whole taskbar and clip it
    /// with a window region, so the region's bounding box is what counts, not the window rect.
    /// </summary>
    internal static List<RectPx> ForeignWidgets(TaskbarInfo taskbar)
    {
        var result = new List<RectPx>();
        Native.GetWindowThreadProcessId(taskbar.Hwnd, out uint explorerPid);
        uint ownPid = (uint)Environment.ProcessId;
        foreach (var child in Native.ChildWindows(taskbar.Hwnd))
        {
            if (Native.GetParent(child) != taskbar.Hwnd || !Native.IsWindowVisible(child)) continue;
            Native.GetWindowThreadProcessId(child, out uint pid);
            if (pid == explorerPid || pid == ownPid) continue;
            if (!Native.TryGetRect(child, out var window) || window.IsEmpty) continue;

            var rect = ForeignWidgetRect(window, Native.GetWindowRgnBox(child, out var box),
                new RectPx(box.Left, box.Top, box.Right, box.Bottom), taskbar.Bounds);
            if (rect is { } r) result.Add(r);
        }
        return result;
    }

    /// <summary>Pure part of <see cref="ForeignWidgets"/>: what a foreign window occupies.</summary>
    internal static RectPx? ForeignWidgetRect(RectPx window, int regionType, RectPx regionBox, RectPx taskbar)
    {
        RectPx rect;
        if (regionType is Native.SIMPLEREGION or Native.COMPLEXREGION)
        {
            // Region coordinates are relative to the window's top-left corner.
            rect = new RectPx(window.Left + regionBox.Left, window.Top + regionBox.Top,
                              window.Left + regionBox.Right, window.Top + regionBox.Bottom);
        }
        else if (regionType == Native.NULLREGION)
        {
            return null; // nothing visible
        }
        else
        {
            // No region: the window itself is the widget, unless it spans (nearly) the whole
            // taskbar, in which case we cannot tell where its content is and ignore it.
            bool horizontal = taskbar.Width >= taskbar.Height;
            int length = horizontal ? window.Width : window.Height;
            int full = horizontal ? taskbar.Width : taskbar.Height;
            if (length >= full * 9 / 10) return null;
            rect = window;
        }
        return rect.IsEmpty || !rect.Intersects(taskbar) ? null : rect;
    }

    private static RectPx? AddRect(List<RectPx> list, System.Windows.Rect rect, RectPx taskbar)
    {
        if (rect.IsEmpty || rect.Width < 1 || rect.Height < 1) return null;
        var r = new RectPx(
            (int)Math.Floor(rect.Left), (int)Math.Floor(rect.Top),
            (int)Math.Ceiling(rect.Right), (int)Math.Ceiling(rect.Bottom));
        if (!r.Intersects(taskbar)) return null;
        list.Add(r);
        return r;
    }
}
