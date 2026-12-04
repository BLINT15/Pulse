using Pulse.Sensors;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Taskbar;

namespace Pulse.Widgets.Flyouts;

/// <summary>
/// Opens and closes the system flyout (main UI thread). A new window is created for every
/// opening and closed when dismissed: a hidden window would keep its software back buffer
/// (5+ MB at 200%) and text caches alive. Creating one takes a few tens of milliseconds.
/// </summary>
public sealed class SystemFlyoutController
{
    private const long ReopenGuardMs = 300;

    private readonly SensorService _sensors;
    private readonly Action _openDeveloperWindow;
    private readonly Action _exit;
    private SystemFlyout? _current;
    private long _closedAt;
    private RectPx _closedAnchor;

    public SystemFlyoutController(SensorService sensors, Action openDeveloperWindow, Action exit)
    {
        _sensors = sensors;
        _openDeveloperWindow = openDeveloperWindow;
        _exit = exit;
    }

    public bool IsOpen => _current is not null;

    /// <summary>A click on the taskbar widget: open next to it, or close if open.</summary>
    public void Toggle(WidgetActivation activation)
    {
        if (_current is not null)
        {
            _current.HideFlyout();
            return;
        }
        // The click that just deactivated (and closed) the flyout must not reopen it.
        if (Environment.TickCount64 - _closedAt < ReopenGuardMs && _closedAnchor == activation.Rect) return;
        ShowAt(activation.Rect, activation.Edge);
    }

    public void ShowAt(RectPx anchor, TaskbarEdge edge)
    {
        _current?.HideFlyout();
        var flyout = new SystemFlyout(_sensors, _openDeveloperWindow, _exit);
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_current, flyout)) _current = null;
            _closedAt = Environment.TickCount64;
            _closedAnchor = anchor;
        };
        _current = flyout;
        flyout.ShowAt(anchor, edge);
    }

    public void Hide() => _current?.HideFlyout();
}
