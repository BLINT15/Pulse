namespace Pulse.Taskbar.Layout;

/// <summary>
/// Pure layout calculation: given what is on a taskbar, decide where each module goes and how
/// big it may be. No Win32 calls here so it can be unit tested.
/// </summary>
public static class LayoutEngine
{
    private static readonly SizeLevel[] DegradeSteps = [SizeLevel.Compact, SizeLevel.Icon, SizeLevel.Hidden];

    /// <param name="previous">
    /// The layout this one replaces. Modules shrink as soon as space runs out, but only grow back
    /// when the bigger size fits with <see cref="LayoutOptions.GrowHysteresisDip"/> to spare, so a
    /// zone whose length wobbles around a threshold (icons coming and going) does not make them
    /// flip between sizes.
    /// </param>
    public static TaskbarLayoutResult Compute(
        TaskbarLayoutInput input,
        IReadOnlyList<ModuleRequest> modules,
        LayoutOptions? options = null,
        TaskbarLayoutResult? previous = null)
    {
        options ??= LayoutOptions.Default;
        var axis = Axis.For(input);
        var zones = FindZones(input, axis, options);

        int Px(double dip) => (int)Math.Round(dip * input.Scale);
        int edgeGap = Px(options.EdgeGapDip);
        bool separators = options.SeparatorGapDip > 0;
        int moduleGap = Px(separators ? options.SeparatorGapDip : options.ModuleGapDip);
        int crossPad = Px(options.CrossPaddingDip);

        var placements = new List<ModulePlacement>(modules.Count);
        var byZone = new Dictionary<ZoneKind, List<ModuleRequest>>();

        foreach (var module in modules)
        {
            var zone = ResolveZone(module.PreferredZone, zones);
            if (zone is null)
            {
                placements.Add(new ModulePlacement(module.Id, module.PreferredZone, SizeLevel.Hidden, default));
                continue;
            }
            if (!byZone.TryGetValue(zone.Kind, out var list)) byZone[zone.Kind] = list = [];
            list.Add(module);
        }

        foreach (var (kind, members) in byZone)
        {
            var zone = zones.First(z => z.Kind == kind);
            var ordered = members.OrderByDescending(m => m.Priority).ThenBy(m => m.Id, StringComparer.Ordinal).ToList();
            var levels = ordered.ToDictionary(m => m.Id, m => m.MaxLevel == SizeLevel.Hidden ? SizeLevel.Icon : m.MaxLevel);
            int usable = zone.Length - 2 * edgeGap;

            int Total()
            {
                var visible = ordered.Where(m => levels[m.Id] != SizeLevel.Hidden).ToList();
                if (visible.Count == 0) return 0;
                return visible.Sum(m => Px(m.LengthDip(levels[m.Id]))) + moduleGap * (visible.Count - 1);
            }

            // Shrink everyone one step at a time, lowest priority first, until it fits.
            foreach (var step in DegradeSteps)
            {
                if (Total() <= usable) break;
                foreach (var m in Enumerable.Reverse(ordered))
                {
                    if (levels[m.Id] < step) levels[m.Id] = step;
                    if (Total() <= usable) break;
                }
            }

            if (previous is not null)
            {
                var growing = ordered
                    .Where(m => previous.Find(m.Id) is { } p && p.Zone == kind && p.Level > levels[m.Id])
                    .ToList();
                if (growing.Count > 0 && usable - Total() < Px(options.GrowHysteresisDip))
                {
                    // Too tight to grow back yet; the previous (smaller) sizes fit with room to spare.
                    foreach (var m in growing) levels[m.Id] = previous.Find(m.Id)!.Level;
                }
            }

            // Lay out: BeforeIcons grows from the zone start, AfterIcons grows from the zone end (next to the tray).
            // Modules that sit next to the icons grow from the other end, away from the icons. The sizes
            // above already fit everyone into the zone, so the two groups cannot overlap.
            // Within a group the modules follow Order along the axis, so a group that grows towards lower
            // coordinates starts with its highest Order; ties put the higher priority at the group's own end.
            bool before = kind == ZoneKind.BeforeIcons;
            var outer = new Cursor(before ? zone.Start + edgeGap : zone.End - edgeGap);
            var inner = new Cursor(before ? zone.End - edgeGap : zone.Start + edgeGap);
            var sequence = ordered
                .OrderBy(m => before != m.NextToIcons ? (long)m.Order : -(long)m.Order)
                .ThenByDescending(m => m.Priority)
                .ThenBy(m => m.Id, StringComparer.Ordinal);
            foreach (var m in sequence)
            {
                var level = levels[m.Id];
                if (level == SizeLevel.Hidden)
                {
                    placements.Add(new ModulePlacement(m.Id, kind, level, default));
                    continue;
                }

                int len = Px(m.LengthDip(level));
                var group = m.NextToIcons ? inner : outer;
                int gap = group.Placed ? moduleGap : 0;
                int start, end;
                RectPx separator = default;
                if (before != m.NextToIcons) // towards higher coordinates
                {
                    start = group.Position + gap;
                    end = start + len;
                    if (separators && group.Placed) separator = axis.ToRect(group.Position, start, crossPad);
                    group.Position = end;
                }
                else
                {
                    end = group.Position - gap;
                    start = end - len;
                    if (separators && group.Placed) separator = axis.ToRect(end, group.Position, crossPad);
                    group.Position = start;
                }
                group.Placed = true;

                placements.Add(new ModulePlacement(m.Id, kind, level, axis.ToRect(start, end, crossPad)) { Separator = separator });
            }
        }

        // Keep output order equal to input order for stable comparisons.
        var order = modules.Select((m, i) => (m.Id, i)).ToDictionary(x => x.Id, x => x.i);
        placements.Sort((a, b) => order[a.Id].CompareTo(order[b.Id]));
        return new TaskbarLayoutResult(zones, placements);
    }

    /// <summary>Finds the free gaps immediately before and after the main icon cluster.</summary>
    public static IReadOnlyList<Zone> FindZones(TaskbarLayoutInput input, LayoutOptions? options = null) =>
        FindZones(input, Axis.For(input), options ?? LayoutOptions.Default);

    private static IReadOnlyList<Zone> FindZones(TaskbarLayoutInput input, Axis axis, LayoutOptions options)
    {
        int Px(double dip) => (int)Math.Round(dip * input.Scale);

        var intervals = new List<(int Start, int End)>();
        foreach (var o in input.Obstacles)
        {
            if (o.IsEmpty || !o.Intersects(input.Taskbar)) continue;
            var (s, e) = axis.Span(o);
            intervals.Add((Math.Max(s, axis.Start), Math.Min(e, axis.End)));
        }
        if (input.MainCluster is { IsEmpty: false } mc && mc.Intersects(input.Taskbar))
        {
            var (s, e) = axis.Span(mc);
            intervals.Add((Math.Max(s, axis.Start), Math.Min(e, axis.End)));
        }
        if (intervals.Count == 0) return [];

        intervals.Sort((a, b) => a.Start.CompareTo(b.Start));
        int tolerance = Px(options.MergeToleranceDip);
        var merged = new List<(int Start, int End)> { intervals[0] };
        foreach (var iv in intervals.Skip(1))
        {
            var last = merged[^1];
            if (iv.Start <= last.End + tolerance)
                merged[^1] = (last.Start, Math.Max(last.End, iv.End));
            else
                merged.Add(iv);
        }

        int mainIndex;
        if (input.MainCluster is { IsEmpty: false } cluster)
        {
            var (s, e) = axis.Span(cluster);
            double center = (s + e) / 2.0;
            mainIndex = merged.FindIndex(m => m.Start <= center && center <= m.End);
            if (mainIndex < 0) mainIndex = LongestIndex(merged);
        }
        else
        {
            mainIndex = LongestIndex(merged);
        }

        int minZone = Px(options.MinZoneDip);
        var zones = new List<Zone>(2);

        int beforeStart = mainIndex > 0 ? merged[mainIndex - 1].End : axis.Start;
        int beforeEnd = merged[mainIndex].Start;
        if (beforeEnd - beforeStart >= minZone) zones.Add(new Zone(ZoneKind.BeforeIcons, beforeStart, beforeEnd));

        int afterStart = merged[mainIndex].End;
        int afterEnd = mainIndex < merged.Count - 1 ? merged[mainIndex + 1].Start : axis.End;
        if (afterEnd - afterStart >= minZone) zones.Add(new Zone(ZoneKind.AfterIcons, afterStart, afterEnd));

        return zones;
    }

    private static int LongestIndex(List<(int Start, int End)> intervals)
    {
        int best = 0;
        for (int i = 1; i < intervals.Count; i++)
            if (intervals[i].End - intervals[i].Start > intervals[best].End - intervals[best].Start) best = i;
        return best;
    }

    private static Zone? ResolveZone(ZoneKind preferred, IReadOnlyList<Zone> zones) =>
        zones.FirstOrDefault(z => z.Kind == preferred) ?? zones.FirstOrDefault();

    /// <summary>Maps between the taskbar's main axis (along the icons) and screen coordinates.</summary>
    private readonly record struct Axis(bool Horizontal, int Start, int End, int CrossStart, int CrossEnd)
    {
        public static Axis For(TaskbarLayoutInput input)
        {
            var tb = input.Taskbar;
            return input.Edge.IsHorizontal()
                ? new Axis(true, tb.Left, tb.Right, tb.Top, tb.Bottom)
                : new Axis(false, tb.Top, tb.Bottom, tb.Left, tb.Right);
        }

        public (int Start, int End) Span(RectPx r) => Horizontal ? (r.Left, r.Right) : (r.Top, r.Bottom);

        public RectPx ToRect(int start, int end, int crossPad) => Horizontal
            ? new RectPx(start, CrossStart + crossPad, end, CrossEnd - crossPad)
            : new RectPx(CrossStart + crossPad, start, CrossEnd - crossPad, end);
    }

    /// <summary>Where the next module of a group goes: the far edge of the last one placed (or the group's start).</summary>
    private sealed class Cursor(int position)
    {
        public int Position { get; set; } = position;
        public bool Placed { get; set; }
    }
}
