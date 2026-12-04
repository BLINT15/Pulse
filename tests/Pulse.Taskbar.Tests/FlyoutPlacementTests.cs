using Pulse.Taskbar.Layout;

namespace Pulse.Taskbar.Tests;

public class FlyoutPlacementTests
{
    private static readonly RectPx Work = new(0, 0, 2560, 1392);

    [Fact]
    public void Bottom_taskbar_opens_above_with_right_edges_aligned()
    {
        var anchor = new RectPx(2000, 1396, 2260, 1436);

        var r = FlyoutPlacement.Compute(anchor, TaskbarEdge.Bottom, Work, 400, 640, 12);

        Assert.Equal(new RectPx(1860, 740, 2260, 1380), r);
    }

    [Fact]
    public void Widget_in_the_left_half_gets_left_edges_aligned()
    {
        var anchor = new RectPx(420, 1396, 760, 1436); // media widget left of the icons

        var r = FlyoutPlacement.Compute(anchor, TaskbarEdge.Bottom, Work, 360, 500, 12);

        Assert.Equal(new RectPx(420, 880, 780, 1380), r);
    }

    [Fact]
    public void Flyout_is_clamped_inside_the_work_area()
    {
        var anchor = new RectPx(4, 1396, 104, 1436); // closer to the screen edge than the gap

        var r = FlyoutPlacement.Compute(anchor, TaskbarEdge.Bottom, Work, 400, 640, 12);

        Assert.Equal(12, r.Left);
    }

    [Fact]
    public void Top_taskbar_opens_below()
    {
        var work = new RectPx(0, 48, 2560, 1440);
        var anchor = new RectPx(2000, 4, 2260, 44);

        var r = FlyoutPlacement.Compute(anchor, TaskbarEdge.Top, work, 400, 640, 12);

        Assert.Equal(60, r.Top);
    }

    [Fact]
    public void Left_taskbar_opens_to_the_right()
    {
        var work = new RectPx(48, 0, 2560, 1440);
        var anchor = new RectPx(4, 1000, 44, 1120);

        var r = FlyoutPlacement.Compute(anchor, TaskbarEdge.Left, work, 400, 640, 12);

        Assert.Equal(new RectPx(60, 480, 460, 1120), r);
    }

    [Fact]
    public void Oversized_flyout_shrinks_to_fit()
    {
        var small = new RectPx(0, 0, 1920, 600);

        var r = FlyoutPlacement.Compute(new RectPx(1500, 604, 1700, 644), TaskbarEdge.Bottom, small, 400, 900, 12);

        Assert.Equal(576, r.Height);
        Assert.Equal(12, r.Top);
    }
}
