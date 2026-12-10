using Pulse.Taskbar.Discovery;
using Pulse.Taskbar.Interop;
using Pulse.Taskbar.Layout;

namespace Pulse.Taskbar.Tests;

public class FrameItemsTests
{
    private static readonly RectPx Taskbar = new(0, 1392, 2560, 1440);

    private static UiaChild Item(string id, int left, int right) => new(id, new RectPx(left, 1392, right, 1440));

    // The 2026-12 taskbar (opened-up repeater): centered task icons, then the tray icons in the same group.
    private static readonly UiaChild[] RepeaterItems =
    [
        Item("StartButton", 816, 861),
        Item("SearchButton", 863, 1083),
        Item("TaskViewButton", 1085, 1129),
        Item("Appid: Example.App1", 1129, 1173),
        Item("Appid: Example.App2", 1173, 1217),
        Item(TaskbarProbe.TrayIconId, 2329, 2361),
        Item(TaskbarProbe.TrayIconId, 2361, 2405),
        Item(TaskbarProbe.TrayIconId, 2409, 2433),
        Item(TaskbarProbe.TrayIconId, 2469, 2544),
        Item(TaskbarProbe.TrayIconId, 2548, 2560),
    ];

    [Fact]
    public void Tray_icons_are_obstacles_but_not_task_icons()
    {
        var obstacles = new List<RectPx>();

        var main = TaskbarProbe.AddFrameItems(RepeaterItems, Taskbar, obstacles);

        Assert.Equal(new RectPx(816, 1392, 1217, 1440), main);
        Assert.Equal(RepeaterItems.Length, obstacles.Count);
    }

    [Fact]
    public void Widgets_go_on_both_sides_again_with_the_new_taskbar()
    {
        var obstacles = new List<RectPx>();
        var main = TaskbarProbe.AddFrameItems(RepeaterItems, Taskbar, obstacles);

        var zones = LayoutEngine.FindZones(new TaskbarLayoutInput(Taskbar, 1.0, TaskbarEdge.Bottom, obstacles, main));

        Assert.Equal(2, zones.Count);
        Assert.Equal(new Zone(ZoneKind.BeforeIcons, 0, 816), zones[0]);
        Assert.Equal(new Zone(ZoneKind.AfterIcons, 1217, 2329), zones[1]);
    }

    [Fact]
    public void Widgets_button_and_empty_or_outside_items_do_not_count()
    {
        var obstacles = new List<RectPx>();
        UiaChild[] items =
        [
            Item("WidgetsButton", 0, 160),
            Item("StartButton", 816, 861),
            new("Hidden", new RectPx(900, 1392, 900, 1440)),
            new("Elsewhere", new RectPx(900, 0, 950, 48)),
        ];

        var main = TaskbarProbe.AddFrameItems(items, Taskbar, obstacles);

        Assert.Equal(new RectPx(816, 1392, 861, 1440), main);
        Assert.Equal(2, obstacles.Count); // the Widgets button still blocks its place
    }
}
