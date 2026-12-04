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
    public void Module_next_to_icons_sits_just_before_the_start_button()
    {
        var tools = Module("tools", zone: ZoneKind.BeforeIcons, full: 38) with { NextToIcons = true };
        var result = LayoutEngine.Compute(Primary(), [Module("media", priority: 30, zone: ZoneKind.BeforeIcons), tools]);

        Assert.Equal(new RectPx(8, 1396, 208, 1436), result.Find("media")!.Rect); // still at the left edge
        // The icons (Start first) begin at 750; edge gap 8 -> ends at 742; width 38.
        Assert.Equal(new RectPx(704, 1396, 742, 1436), result.Find("tools")!.Rect);
    }

    [Fact]
    public void Module_next_to_icons_follows_the_icons_when_they_move()
    {
        var tools = Module("tools", zone: ZoneKind.BeforeIcons, full: 38) with { NextToIcons = true };
        var icons = new RectPx(700, 1392, 1861, 1440); // one more app open: the centered cluster grew
        var input = new TaskbarLayoutInput(PrimaryTaskbar, 1.0, TaskbarEdge.Bottom, [icons, Tray], icons);

        Assert.Equal(new RectPx(654, 1396, 692, 1436), LayoutEngine.Compute(input, [tools]).Placements[0].Rect);
    }

    [Fact]
    public void Modules_next_to_icons_stack_away_from_the_icons_by_priority()
    {
        var a = Module("a", priority: 20, zone: ZoneKind.BeforeIcons, full: 40) with { NextToIcons = true };
        var b = Module("b", priority: 10, zone: ZoneKind.BeforeIcons, full: 40) with { NextToIcons = true };
        var result = LayoutEngine.Compute(Primary(), [b, a]);

        Assert.Equal(new RectPx(702, 1396, 742, 1436), result.Find("a")!.Rect);
        Assert.Equal(new RectPx(656, 1396, 696, 1436), result.Find("b")!.Rect); // module gap 6
    }

    [Fact]
    public void Module_next_to_icons_after_them_follows_the_last_icon()
    {
        var x = Module("x", zone: ZoneKind.AfterIcons, full: 40) with { NextToIcons = true };
        var result = LayoutEngine.Compute(Primary(), [Module("sys"), x]);

        Assert.Equal(new RectPx(1819, 1396, 1859, 1436), result.Find("x")!.Rect); // icons end 1811 + 8
        Assert.Equal(new RectPx(2121, 1396, 2321, 1436), result.Find("sys")!.Rect);
    }

    [Fact]
    public void Module_next_to_icons_shares_a_tight_zone_without_overlap()
    {
        // Zone 0..260, usable 244: media 200 + 6 + tools 40 = 246 does not fit, so media (the bigger
        // one; tools cannot get smaller) goes compact: 110 + 6 + 40 = 156.
        var icons = new RectPx(260, 1392, 1811, 1440);
        var input = new TaskbarLayoutInput(PrimaryTaskbar, 1.0, TaskbarEdge.Bottom, [icons, Tray], icons);
        var tools = Module("tools", priority: 22, zone: ZoneKind.BeforeIcons, full: 40, compact: 40, icon: 40) with { NextToIcons = true };
        var media = Module("media", priority: 30, zone: ZoneKind.BeforeIcons);

        var result = LayoutEngine.Compute(input, [media, tools]);

        Assert.Equal(SizeLevel.Compact, result.Find("media")!.Level);
        Assert.Equal(new RectPx(8, 1396, 118, 1436), result.Find("media")!.Rect);
        Assert.Equal(new RectPx(212, 1396, 252, 1436), result.Find("tools")!.Rect);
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

    // ---- size limit and hysteresis (F4) ----------------------------------------------------------

    /// <summary>After-icons zone from the icons (1811) to a tray starting at <paramref name="trayStart"/>.</summary>
    private static TaskbarLayoutInput WithTrayAt(int trayStart) =>
        new(PrimaryTaskbar, 1.0, TaskbarEdge.Bottom, [Icons, new RectPx(trayStart, 1392, 2560, 1440)], Icons);

    [Fact]
    public void Size_limit_caps_the_level_even_with_room_to_spare()
    {
        var limited = Module("sys") with { MaxLevel = SizeLevel.Compact };

        var p = LayoutEngine.Compute(Primary(), [limited]).Placements[0];

        Assert.Equal(SizeLevel.Compact, p.Level);
        Assert.Equal(110, p.Rect.Width);
    }

    [Fact]
    public void Size_limited_module_still_shrinks_when_needed()
    {
        // Zone 1811..1900 = 89 px, usable 73: compact (110) no, icon (40) yes.
        var limited = Module("sys") with { MaxLevel = SizeLevel.Compact };

        var p = LayoutEngine.Compute(WithTrayAt(1900), [limited]).Placements[0];

        Assert.Equal(SizeLevel.Icon, p.Level);
    }

    [Fact]
    public void Shrunk_module_grows_back_only_with_room_to_spare()
    {
        // Full needs 200 px; usable = zone - 16. Zone 1811..2030 = 219 -> usable 203: fits by 3 px.
        var sys = Module("sys");
        var squeezed = LayoutEngine.Compute(WithTrayAt(1980), [sys]);
        Assert.Equal(SizeLevel.Compact, squeezed.Placements[0].Level);

        var barelyFits = LayoutEngine.Compute(WithTrayAt(2030), [sys], previous: squeezed);
        Assert.Equal(SizeLevel.Compact, barelyFits.Placements[0].Level); // 3 px spare < 16 DIP

        var roomy = LayoutEngine.Compute(WithTrayAt(2050), [sys], previous: squeezed);
        Assert.Equal(SizeLevel.Full, roomy.Placements[0].Level); // 23 px spare
    }

    [Fact]
    public void Without_a_previous_layout_the_biggest_fitting_size_wins()
    {
        var p = LayoutEngine.Compute(WithTrayAt(2030), [Module("sys")]).Placements[0];

        Assert.Equal(SizeLevel.Full, p.Level);
    }

    [Fact]
    public void Shrinking_is_never_delayed()
    {
        var sys = Module("sys");
        var full = LayoutEngine.Compute(WithTrayAt(2329), [sys]);
        Assert.Equal(SizeLevel.Full, full.Placements[0].Level);

        // Zone 1811..2020 = 209, usable 193 < 200: must shrink at once.
        var tight = LayoutEngine.Compute(WithTrayAt(2020), [sys], previous: full);

        Assert.Equal(SizeLevel.Compact, tight.Placements[0].Level);
    }

    [Fact]
    public void Wobbling_zone_does_not_flip_sizes()
    {
        var sys = Module("sys");
        TaskbarLayoutResult? previous = null;
        var levels = new List<SizeLevel>();
        // The tray edge moves back and forth by 10 px around the Full threshold (1811 + 16 + 200 = 2027).
        foreach (int trayStart in new[] { 2020, 2030, 2020, 2030, 2025, 2034 })
        {
            previous = LayoutEngine.Compute(WithTrayAt(trayStart), [sys], previous: previous);
            levels.Add(previous.Placements[0].Level);
        }

        Assert.All(levels, l => Assert.Equal(SizeLevel.Compact, l));
    }

    // ---- order ------------------------------------------------------------------------------

    [Fact]
    public void Order_puts_modules_left_to_right_on_the_left_side_whatever_their_priority()
    {
        var media = Module("media", priority: 30, zone: ZoneKind.BeforeIcons, full: 100) with { Order = 1 };
        var pomodoro = Module("pomodoro", priority: 15, zone: ZoneKind.BeforeIcons, full: 50) with { Order = 0 };

        var result = LayoutEngine.Compute(Primary(), [media, pomodoro]);

        Assert.Equal(new RectPx(8, 1396, 58, 1436), result.Find("pomodoro")!.Rect);   // first from the left edge
        Assert.Equal(new RectPx(64, 1396, 164, 1436), result.Find("media")!.Rect);     // gap 6
    }

    [Fact]
    public void Order_runs_left_to_right_on_the_right_side_too()
    {
        // The right side fills from the tray leftwards, but the order still reads left to right.
        var audio = Module("audio", priority: 10, full: 40) with { Order = 0 };
        var system = Module("system", priority: 20, full: 100) with { Order = 1 };

        var result = LayoutEngine.Compute(Primary(), [system, audio]);

        Assert.Equal(new RectPx(2221, 1396, 2321, 1436), result.Find("system")!.Rect); // next to the tray
        Assert.Equal(new RectPx(2175, 1396, 2215, 1436), result.Find("audio")!.Rect);

        var swapped = LayoutEngine.Compute(Primary(), [system with { Order = 0 }, audio with { Order = 1 }]);
        Assert.Equal(new RectPx(2281, 1396, 2321, 1436), swapped.Find("audio")!.Rect);
        Assert.Equal(new RectPx(2175, 1396, 2275, 1436), swapped.Find("system")!.Rect);
    }

    [Fact]
    public void Order_runs_left_to_right_beside_the_start_button()
    {
        var tools = Module("tools", priority: 22, zone: ZoneKind.BeforeIcons, full: 112) with { NextToIcons = true, Order = 0 };
        var clipboard = Module("clipboard", priority: 25, zone: ZoneKind.BeforeIcons, full: 38) with { NextToIcons = true, Order = 1 };

        var result = LayoutEngine.Compute(Primary(), [tools, clipboard]);

        Assert.Equal(new RectPx(704, 1396, 742, 1436), result.Find("clipboard")!.Rect); // right before Start
        Assert.Equal(new RectPx(586, 1396, 698, 1436), result.Find("tools")!.Rect);

        var swapped = LayoutEngine.Compute(Primary(), [tools with { Order = 1 }, clipboard with { Order = 0 }]);
        Assert.Equal(new RectPx(630, 1396, 742, 1436), swapped.Find("tools")!.Rect);
        Assert.Equal(new RectPx(586, 1396, 624, 1436), swapped.Find("clipboard")!.Rect);
    }

    [Fact]
    public void Order_does_not_change_who_shrinks_first()
    {
        // Zone 1811..2329, usable 502. Both Full (300 + 250 + 6) do not fit: the lower priority shrinks,
        // even though it comes first in the order.
        var low = Module("low", priority: 10, full: 300, compact: 150) with { Order = 0 };
        var high = Module("high", priority: 20, full: 250, compact: 120) with { Order = 1 };

        var result = LayoutEngine.Compute(Primary(), [low, high]);

        Assert.Equal(SizeLevel.Compact, result.Find("low")!.Level);
        Assert.Equal(SizeLevel.Full, result.Find("high")!.Level);
    }

    // ---- separators -------------------------------------------------------------------------

    [Fact]
    public void Separators_widen_the_gap_and_mark_it_on_the_second_module()
    {
        var media = Module("media", zone: ZoneKind.BeforeIcons, full: 100) with { Order = 0 };
        var pomodoro = Module("pomodoro", zone: ZoneKind.BeforeIcons, full: 50) with { Order = 1 };

        var result = LayoutEngine.Compute(Primary(), [media, pomodoro], LayoutOptions.WithSeparators);

        var first = result.Find("media")!;
        var second = result.Find("pomodoro")!;
        Assert.Equal(new RectPx(8, 1396, 108, 1436), first.Rect);
        Assert.True(first.Separator.IsEmpty); // nothing before the first one
        Assert.Equal(new RectPx(121, 1396, 171, 1436), second.Rect); // gap 13
        Assert.Equal(new RectPx(108, 1396, 121, 1436), second.Separator);
        Assert.Equal(new RectPx(108, 1396, 171, 1436), second.Window); // the window covers the gap too
    }

    [Fact]
    public void Separators_on_the_right_side_sit_in_the_gap_towards_the_icons()
    {
        var audio = Module("audio", full: 40) with { Order = 0 };
        var system = Module("system", full: 100) with { Order = 1 };

        var result = LayoutEngine.Compute(Primary(), [audio, system], LayoutOptions.WithSeparators);

        Assert.Equal(new RectPx(2221, 1396, 2321, 1436), result.Find("system")!.Rect);
        Assert.True(result.Find("system")!.Separator.IsEmpty);
        Assert.Equal(new RectPx(2168, 1396, 2208, 1436), result.Find("audio")!.Rect);
        Assert.Equal(new RectPx(2208, 1396, 2221, 1436), result.Find("audio")!.Separator);
    }

    [Fact]
    public void No_separator_between_groups_that_do_not_touch()
    {
        // The left edge group and the group beside Start are far apart: a line there would float.
        var media = Module("media", zone: ZoneKind.BeforeIcons, full: 100);
        var tools = Module("tools", zone: ZoneKind.BeforeIcons, full: 40) with { NextToIcons = true };

        var result = LayoutEngine.Compute(Primary(), [media, tools], LayoutOptions.WithSeparators);

        Assert.All(result.Placements, p => Assert.True(p.Separator.IsEmpty));
        Assert.Equal(new RectPx(702, 1396, 742, 1436), result.Find("tools")!.Rect);
    }

    [Fact]
    public void Separators_scale_with_the_monitor()
    {
        var a = Module("a", zone: ZoneKind.BeforeIcons, full: 100) with { Order = 0 };
        var b = Module("b", zone: ZoneKind.BeforeIcons, full: 50) with { Order = 1 };
        var input = new TaskbarLayoutInput(new RectPx(0, 0, 3840, 96), 2.0, TaskbarEdge.Bottom,
            [new RectPx(1500, 0, 2300, 96)], new RectPx(1500, 0, 2300, 96));

        var result = LayoutEngine.Compute(input, [a, b], LayoutOptions.WithSeparators);

        Assert.Equal(new RectPx(16, 8, 216, 88), result.Find("a")!.Rect);
        Assert.Equal(new RectPx(216, 8, 242, 88), result.Find("b")!.Separator); // 13 DIP = 26 px
        Assert.Equal(new RectPx(242, 8, 342, 88), result.Find("b")!.Rect);
    }

    [Fact]
    public void A_hidden_module_leaves_no_separator_behind()
    {
        // Zone 0..750, usable 734. a (Full 700) + gap + b: b has no room even as an icon and hides.
        var a = Module("a", priority: 20, zone: ZoneKind.BeforeIcons, full: 700, compact: 690, icon: 680) with { Order = 0 };
        var b = Module("b", priority: 10, zone: ZoneKind.BeforeIcons, full: 300, compact: 200, icon: 100) with { Order = 1 };

        var result = LayoutEngine.Compute(Primary(), [a, b], LayoutOptions.WithSeparators);

        Assert.Equal(SizeLevel.Hidden, result.Find("b")!.Level);
        Assert.All(result.Placements, p => Assert.True(p.Separator.IsEmpty));
    }
}
