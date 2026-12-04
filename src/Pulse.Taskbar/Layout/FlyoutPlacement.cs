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

        // On a horizontal taskbar the flyout grows away from the nearer screen edge: widgets in
        // the left half get left edges aligned, widgets in the right half right edges aligned.
        bool leftHalf = anchor.Left + anchor.Width / 2 < workArea.Left + workArea.Width / 2;
        int alignedX = leftHalf ? anchor.Left : anchor.Right - width;

        int x, y;
        switch (edge)
        {
            case TaskbarEdge.Top:
                x = alignedX;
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
            default: // Bottom: just above the taskbar
                x = alignedX;
                y = workArea.Bottom - gap - height;
                break;
        }

        x = Math.Clamp(x, workArea.Left + gap, workArea.Right - gap - width);
        y = Math.Clamp(y, workArea.Top + gap, workArea.Bottom - gap - height);
        return RectPx.FromSize(x, y, width, height);
    }
}
