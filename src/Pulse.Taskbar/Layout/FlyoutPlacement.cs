namespace Pulse.Taskbar.Layout;

/// <summary>Where to open a flyout for a widget, in physical pixels. Pure, so it is unit tested.</summary>
public static class FlyoutPlacement
{
    /// <param name="anchor">The widget that was clicked (screen pixels).</param>
    /// <param name="edge">Edge of the taskbar the widget lives on.</param>
    /// <param name="workArea">Work area of the anchor's monitor (excludes the taskbar).</param>
    /// <param name="width">Flyout width in pixels.</param>
    /// <param name="height">Flyout height in pixels.</param>
    /// <param name="gap">Distance from the taskbar and from the screen edges, in pixels.</param>
    public static RectPx Compute(RectPx anchor, TaskbarEdge edge, RectPx workArea, int width, int height, int gap)
    {
        width = Math.Min(width, workArea.Width - 2 * gap);
        height = Math.Min(height, workArea.Height - 2 * gap);

        int x, y;
        switch (edge)
        {
            case TaskbarEdge.Top:
                x = anchor.Right - width;
                y = workArea.Top + gap;
                break;
            case TaskbarEdge.Left:
                x = workArea.Left + gap;
                y = anchor.Bottom - height;
                break;
            case TaskbarEdge.Right:
                x = workArea.Right - gap - width;
                y = anchor.Bottom - height;
                break;
            default: // Bottom: right edges aligned, just above the taskbar
                x = anchor.Right - width;
                y = workArea.Bottom - gap - height;
                break;
        }

        x = Math.Clamp(x, workArea.Left + gap, workArea.Right - gap - width);
        y = Math.Clamp(y, workArea.Top + gap, workArea.Bottom - gap - height);
        return RectPx.FromSize(x, y, width, height);
    }
}
