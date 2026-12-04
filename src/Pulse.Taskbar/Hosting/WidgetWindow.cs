using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Pulse.Taskbar.Interop;
using Pulse.Taskbar.Layout;

namespace Pulse.Taskbar.Hosting;

/// <summary>
/// One transparent child window inside a taskbar, sized exactly to its widget.
/// Lives on the taskbar UI thread; every member must be called from that thread.
/// </summary>
internal sealed class WidgetWindow : IDisposable
{
    private const string BridgeClass = "Windows.UI.Composition.DesktopWindowContentBridge";

    private readonly HwndSource _source;
    private readonly nint _parent;
    private bool _visible;
    private RectPx _rect;

    public WidgetWindow(nint parent, string name, FrameworkElement content)
    {
        _parent = parent;
        var parameters = new HwndSourceParameters("Pulse." + name)
        {
            ParentWindow = parent,
            // Created directly as a child of the taskbar (no SetParent dance), hidden until placed.
            WindowStyle = Native.WS_CHILD | Native.WS_CLIPSIBLINGS | Native.WS_CLIPCHILDREN,
            // NOPARENTNOTIFY: creation/destruction must not SendMessage into a possibly hung Explorer.
            ExtendedWindowStyle = Native.WS_EX_NOACTIVATE | Native.WS_EX_NOPARENTNOTIFY,
            UsesPerPixelTransparency = true,
            PositionX = 0,
            PositionY = 0,
            Width = 1,
            Height = 1,
            RestoreFocusMode = System.Windows.Input.RestoreFocusMode.None,
            AcquireHwndFocusInMenuMode = false,
        };

        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);
        _source.Disposed += (_, _) =>
        {
            IsAlive = false;
            Destroyed?.Invoke(this);
        };
        if (_source.CompositionTarget is { } target) target.BackgroundColor = Colors.Transparent;
        _source.SizeToContent = SizeToContent.Manual;
        _source.RootVisual = content;
    }

    public event Action<WidgetWindow>? Destroyed;

    public bool IsAlive { get; private set; } = true;

    public nint Hwnd => _source.Handle;

    public string Describe() =>
        $"hwnd=0x{Hwnd:X} style=0x{Native.GetWindowLongPtr(Hwnd, Native.GWL_STYLE):X8} " +
        $"exstyle=0x{Native.GetWindowLongPtr(Hwnd, Native.GWL_EXSTYLE):X8} parent=0x{Native.GetParent(Hwnd):X}";

    /// <summary>Test hook: swaps the visual tree (see <see cref="TaskbarHost.InjectRenderFault"/>).</summary>
    public void ReplaceContent(FrameworkElement content) => _source.RootVisual = content;

    /// <summary>Moves/resizes to a rectangle given in physical screen pixels.</summary>
    public void Place(RectPx screen, bool visible)
    {
        if (!IsAlive) return;

        if (!visible)
        {
            if (_visible)
            {
                Native.SetWindowPos(Hwnd, 0, 0, 0, 0, 0,
                    Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_HIDEWINDOW);
                _visible = false;
            }
            return;
        }

        if (_visible && screen == _rect) return;

        var pt = new POINT { X = screen.Left, Y = screen.Top };
        Native.ScreenToClient(_parent, ref pt);
        Native.SetWindowPos(Hwnd, Native.HWND_TOP, pt.X, pt.Y, screen.Width, screen.Height,
            Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER | Native.SWP_SHOWWINDOW);
        _visible = true;
        _rect = screen;
    }

    /// <summary>
    /// Explorer's XAML content bridge covers the whole taskbar. If it ended up above us
    /// (Explorer re-created it, for example), move back to the top of the sibling list.
    /// </summary>
    public bool EnsureOnTop()
    {
        if (!IsAlive || !_visible) return false;
        for (nint prev = Native.GetWindow(Hwnd, Native.GW_HWNDPREV); prev != 0; prev = Native.GetWindow(prev, Native.GW_HWNDPREV))
        {
            if (Native.ClassOf(prev) != BridgeClass) continue;
            Native.SetWindowPos(Hwnd, Native.HWND_TOP, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
            return true;
        }
        return false;
    }

    private static nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        switch (msg)
        {
            case Native.WM_MOUSEACTIVATE:
                // Clicking a widget must not activate the taskbar / steal the foreground (games!).
                handled = true;
                return Native.MA_NOACTIVATE;
            case Native.WM_GETOBJECT:
                // Keep accessibility clients (including our own taskbar probe walking Explorer's
                // tree) from synchronously calling into this thread. Revisit for a11y later.
                handled = true;
                return 0;
        }
        return 0;
    }

    public void Dispose()
    {
        if (!_source.IsDisposed) _source.Dispose();
        IsAlive = false;
    }
}

/// <summary>Throws from <see cref="OnRender"/>, i.e. on every render pass, to test fault isolation.</summary>
internal sealed class FaultingElement(string moduleId) : FrameworkElement
{
    protected override void OnRender(DrawingContext drawingContext) =>
        throw new InjectedFaultException(moduleId, "render");
}
