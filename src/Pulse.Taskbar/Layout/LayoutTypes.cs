namespace Pulse.Taskbar.Layout;

/// <summary>Rectangle in physical screen pixels (left/top inclusive, right/bottom exclusive).</summary>
public readonly record struct RectPx(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public bool IsEmpty => Width <= 0 || Height <= 0;
    public double CenterX => (Left + Right) / 2.0;
    public double CenterY => (Top + Bottom) / 2.0;

    public static RectPx FromSize(int left, int top, int width, int height) => new(left, top, left + width, top + height);

    public bool Intersects(RectPx other) =>
        Left < other.Right && other.Left < Right && Top < other.Bottom && other.Top < Bottom;

    public RectPx Union(RectPx other) => new(
        Math.Min(Left, other.Left), Math.Min(Top, other.Top),
        Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));

    public override string ToString() => $"({Left},{Top})-({Right},{Bottom}) {Width}x{Height}";
}

public enum TaskbarEdge { Bottom, Top, Left, Right }

public static class TaskbarEdgeExtensions
{
    public static bool IsHorizontal(this TaskbarEdge edge) => edge is TaskbarEdge.Bottom or TaskbarEdge.Top;
}

/// <summary>
/// Where a module wants to live. <see cref="BeforeIcons"/> is the free space before the main
/// icon cluster (left on a centered taskbar), <see cref="AfterIcons"/> the space between the
/// icons and the tray.
/// </summary>
public enum ZoneKind { BeforeIcons, AfterIcons }

/// <summary>Size steps a module degrades through when space runs out.</summary>
public enum SizeLevel { Full, Compact, Icon, Hidden }

/// <summary>A module's space request. Lengths are along the taskbar's main axis, in DIPs.</summary>
public sealed record ModuleRequest(
    string Id,
    int Priority,
    ZoneKind PreferredZone,
    double FullDip,
    double CompactDip,
    double IconDip)
{
    /// <summary>The largest level allowed (the user's size limit); the module still shrinks below it.</summary>
    public SizeLevel MaxLevel { get; init; } = SizeLevel.Full;

    /// <summary>
    /// Sits right next to the icon cluster instead of at the far end of its zone: in
    /// <see cref="ZoneKind.BeforeIcons"/> just before the Start button (it moves with the icons),
    /// in <see cref="ZoneKind.AfterIcons"/> just after the last icon.
    /// </summary>
    public bool NextToIcons { get; init; }

    public double LengthDip(SizeLevel level) => level switch
    {
        SizeLevel.Full => FullDip,
        SizeLevel.Compact => CompactDip,
        SizeLevel.Icon => IconDip,
        _ => 0,
    };
}

public sealed record LayoutOptions(
    double EdgeGapDip = 8,
    double ModuleGapDip = 6,
    double CrossPaddingDip = 4,
    double MinZoneDip = 24,
    double MergeToleranceDip = 4,
    double GrowHysteresisDip = 16)
{
    public static LayoutOptions Default { get; } = new();
}

/// <summary>Everything the layout engine needs to know about one taskbar.</summary>
/// <param name="Taskbar">Taskbar window bounds.</param>
/// <param name="Scale">DPI scale of the taskbar's monitor (1.0 = 96 DPI).</param>
/// <param name="Edge">Screen edge the taskbar is docked to.</param>
/// <param name="Obstacles">Rectangles of taskbar content we must not cover (buttons, tray, clock).</param>
/// <param name="MainCluster">Bounds of the task button cluster, if known.</param>
public sealed record TaskbarLayoutInput(
    RectPx Taskbar,
    double Scale,
    TaskbarEdge Edge,
    IReadOnlyList<RectPx> Obstacles,
    RectPx? MainCluster);

/// <summary>A free zone along the main axis, in physical pixels.</summary>
public sealed record Zone(ZoneKind Kind, int Start, int End)
{
    public int Length => End - Start;
}

public sealed record ModulePlacement(string Id, ZoneKind Zone, SizeLevel Level, RectPx Rect);

public sealed class TaskbarLayoutResult
{
    public TaskbarLayoutResult(IReadOnlyList<Zone> zones, IReadOnlyList<ModulePlacement> placements)
    {
        Zones = zones;
        Placements = placements;
    }

    public IReadOnlyList<Zone> Zones { get; }
    public IReadOnlyList<ModulePlacement> Placements { get; }

    public ModulePlacement? Find(string id) => Placements.FirstOrDefault(p => p.Id == id);

    public bool SameAs(TaskbarLayoutResult? other) =>
        other is not null && Zones.SequenceEqual(other.Zones) && Placements.SequenceEqual(other.Placements);
}
