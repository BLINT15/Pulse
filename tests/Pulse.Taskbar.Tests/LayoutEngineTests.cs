using Pulse.Taskbar.Layout;

namespace Pulse.Taskbar.Tests;

public class LayoutEngineTests
{
    // Real measurements from the primary monitor (2560x1440, 100%, centered taskbar), 2026-12-04.
    private static readonly RectPx PrimaryTaskbar = new(0, 1392, 2560, 1440);
    private static readonly RectPx Icons = new(750, 1392, 1811, 1440);
    private static readonly RectPx Tray = new(2329, 1392, 2560, 1440);

    private static TaskbarLayoutInput Primary(double scale = 1.0, params RectPx[] extra) =>
        new(PrimaryTaskbar, scale, TaskbarEdge.Bottom, [Icons, Tray, .. extra], Icons);

    private static ModuleRequest Module(string id, int priority = 0, ZoneKind zone = ZoneKind.AfterIcons,
        double full = 200, double compact = 110, double icon = 40) =>
        new(id, priority, zone, full, compact, icon);

    [Fact]
    public void Centered_taskbar_has_zones_before_and_after_icons()
    {
        var zones = LayoutEngine.FindZones(Primary());

        Assert.Equal(
            new[] { new Zone(ZoneKind.BeforeIcons, 0, 750), new Zone(ZoneKind.AfterIcons, 1811, 2329) },
            zones);
    }

    [Fact]
    public void AfterIcons_module_sits_next_to_tray_with_gaps()
    {
        var result = LayoutEngine.Compute(Primary(), [Module("sys")]);

        var p = Assert.Single(result.Placements);
        Assert.Equal(SizeLevel.Full, p.Level);
        // zone end 2329 - edge gap 8 = 2321; width 200; cross padding 4.
        Assert.Equal(new RectPx(2121, 1396, 2321, 1436), p.Rect);
    }

    [Fact]
    public void BeforeIcons_module_starts_at_left_edge()
    {
        var result = LayoutEngine.Compute(Primary(), [Module("media", zone: ZoneKind.BeforeIcons)]);

        Assert.Equal(new RectPx(8, 1396, 208, 1436), result.Placements[0].Rect);
    }

    [Fact]
    public void Module_shrinks_to_compact_when_full_does_not_fit()
    {
        // After-icons zone: 1811..1980 = 169 px, usable 153 px -> 200 no, 110 yes.
        var tray = new RectPx(1980, 1392, 2560, 1440);
        var input = new TaskbarLayoutInput(PrimaryTaskbar, 1.0, TaskbarEdge.Bottom, [Icons, tray], Icons);

        var p = LayoutEngine.Compute(input, [Module("sys")]).Placements[0];

        Assert.Equal(SizeLevel.Compact, p.Level);
        Assert.Equal(110, p.Rect.Width);
    }

    [Fact]
    public void Module_hides_when_nothing_fits()
    {
        // 1811..1840 = 29 px zone, usable 13 px: even the 40 px icon does not fit.
        var tray = new RectPx(1840, 1392, 2560, 1440);
        var input = new TaskbarLayoutInput(PrimaryTaskbar, 1.0, TaskbarEdge.Bottom, [Icons, tray], Icons);

        var p = LayoutEngine.Compute(input, [Module("sys")]).Placements[0];

        Assert.Equal(SizeLevel.Hidden, p.Level);
    }

    [Fact]
    public void Lower_priority_module_degrades_first()
    {
        // zone 1811..2329 = 518, usable 502. Full+Full+gap = 406? use bigger modules to force a squeeze.
        var high = Module("high", priority: 10, full: 300, compact: 150);
        var low = Module("low", priority: 1, full: 300, compact: 150);

        var result = LayoutEngine.Compute(Primary(), [high, low]);

        Assert.Equal(SizeLevel.Full, result.Find("high")!.Level);   // 300
        Assert.Equal(SizeLevel.Compact, result.Find("low")!.Level); // 150 + 6 gap = 456 <= 502
        // High priority module is closest to the tray.
        Assert.True(result.Find("high")!.Rect.Left > result.Find("low")!.Rect.Left);
    }

    [Fact]
    public void Scale_200_percent_doubles_sizes_and_gaps()
    {
        var tb = new RectPx(-6399, 624, -2559, 720);       // 4K taskbar at 200%
        var icons = new RectPx(-5541, 624, -3771, 720);
        var input = new TaskbarLayoutInput(tb, 2.0, TaskbarEdge.Bottom, [icons], icons);

        var p = LayoutEngine.Compute(input, [Module("sys")]).Placements[0];

        // After-icons zone runs to the taskbar end (no tray on this secondary taskbar).
        Assert.Equal(new RectPx(-2559 - 16 - 400, 632, -2559 - 16, 712), p.Rect);
    }

    [Fact]
    public void Missing_preferred_zone_falls_back_to_the_other_zone()
    {
        // Left-aligned taskbar: icons start at the very left, so there is no BeforeIcons zone.
        var icons = new RectPx(12, 1392, 900, 1440);
        var input = new TaskbarLayoutInput(PrimaryTaskbar, 1.0, TaskbarEdge.Bottom, [icons, Tray], icons);

        var p = LayoutEngine.Compute(input, [Module("media", zone: ZoneKind.BeforeIcons)]).Placements[0];

        Assert.Equal(ZoneKind.AfterIcons, p.Zone);
        Assert.Equal(SizeLevel.Full, p.Level);
    }

    [Fact]
    public void Widgets_button_on_the_left_limits_the_before_zone()
    {
        var widgets = new RectPx(0, 1392, 180, 1440);

        var zones = LayoutEngine.FindZones(Primary(1.0, widgets));

        Assert.Equal(new Zone(ZoneKind.BeforeIcons, 180, 750), zones[0]);
    }

    [Fact]
    public void Adjacent_buttons_are_merged_into_one_cluster()
    {
        // Start, search and task buttons with 2 px gaps must not produce zones between them.
        var start = new RectPx(750, 1392, 795, 1440);
        var search = new RectPx(797, 1392, 1017, 1440);
        var tasks = new RectPx(1019, 1392, 1811, 1440);
        var input = new TaskbarLayoutInput(PrimaryTaskbar, 1.0, TaskbarEdge.Bottom, [start, search, tasks, Tray], null);

        var zones = LayoutEngine.FindZones(input);

        Assert.Equal(2, zones.Count);
        Assert.Equal(new Zone(ZoneKind.AfterIcons, 1811, 2329), zones[1]);
    }

    [Fact]
    public void Vertical_left_taskbar_lays_out_along_y()
    {
        var tb = new RectPx(0, 0, 48, 1392);
        var icons = new RectPx(0, 400, 48, 1000);
        var tray = new RectPx(0, 1200, 48, 1392);
        var input = new TaskbarLayoutInput(tb, 1.0, TaskbarEdge.Left, [icons, tray], icons);

        var p = LayoutEngine.Compute(input, [Module("sys", full: 120)]).Placements[0];

        // After-icons zone 1000..1200, usable 184 -> 120 fits; anchored to the tray end.
        Assert.Equal(new RectPx(4, 1072, 44, 1192), p.Rect);
    }

    [Fact]
    public void No_obstacles_means_no_zones_and_hidden_modules()
    {
        var input = new TaskbarLayoutInput(PrimaryTaskbar, 1.0, TaskbarEdge.Bottom, [], null);

        var result = LayoutEngine.Compute(input, [Module("sys")]);

        Assert.Empty(result.Zones);
        Assert.Equal(SizeLevel.Hidden, result.Placements[0].Level);
    }

    [Fact]
    public void Same_input_gives_equal_results()
    {
        var a = LayoutEngine.Compute(Primary(), [Module("sys")]);
        var b = LayoutEngine.Compute(Primary(), [Module("sys")]);

        Assert.True(a.SameAs(b));
    }
}
