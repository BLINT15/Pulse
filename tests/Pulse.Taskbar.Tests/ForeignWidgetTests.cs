using Pulse.Taskbar.Discovery;
using Pulse.Taskbar.Layout;

namespace Pulse.Taskbar.Tests;

public class ForeignWidgetTests
{
    private static readonly RectPx Taskbar = new(0, 1392, 2560, 1440);

    [Fact]
    public void Full_width_window_clipped_by_a_region_counts_only_the_region()
    {
        // FluentFlyout 2.9: window spans the taskbar, region (20,3)-(405,44) is the widget.
        var r = TaskbarProbe.ForeignWidgetRect(Taskbar, regionType: 3, new RectPx(20, 3, 405, 44), Taskbar);

        Assert.Equal(new RectPx(20, 1395, 405, 1436), r);
    }

    [Fact]
    public void Small_window_without_region_is_the_widget_itself()
    {
        var window = new RectPx(300, 1396, 600, 1436);

        var r = TaskbarProbe.ForeignWidgetRect(window, regionType: 0, default, Taskbar);

        Assert.Equal(window, r);
    }

    [Fact]
    public void Full_width_window_without_region_is_ignored()
    {
        Assert.Null(TaskbarProbe.ForeignWidgetRect(Taskbar, regionType: 0, default, Taskbar));
    }

    [Fact]
    public void Empty_region_is_ignored()
    {
        Assert.Null(TaskbarProbe.ForeignWidgetRect(Taskbar, regionType: 1, default, Taskbar));
    }

    [Fact]
    public void Foreign_widget_left_of_the_icons_shrinks_the_before_zone()
    {
        var input = new TaskbarLayoutInput(
            Taskbar,
            1.0,
            TaskbarEdge.Bottom,
            [new RectPx(20, 1395, 405, 1436), new RectPx(2329, 1392, 2560, 1440)],
            new RectPx(772, 1392, 1789, 1440));

        var zones = LayoutEngine.FindZones(input);

        var before = Assert.Single(zones, z => z.Kind == ZoneKind.BeforeIcons);
        Assert.Equal(405, before.Start);
        Assert.Equal(772, before.End);
    }
}
