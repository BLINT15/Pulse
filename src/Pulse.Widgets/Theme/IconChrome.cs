using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using Pulse.Core.Settings;

namespace Pulse.Widgets.Theme;

/// <summary>
/// The shared look of icon-only widgets (settings: "Gombstílus"). With <see cref="IconStyle.Default"/>
/// every widget keeps its own look. With any other style a widget that shows only its icon draws
/// this button shape behind the icon first, and lets the shape show hover and press too, so all
/// icon buttons on the taskbar match. Any thread may draw; the style is set by the app and the
/// widgets are rebuilt after a change.
/// </summary>
public static class IconChrome
{
    /// <summary>Side of the shape in DIPs (the widgets are 40 DIP high on a 48 DIP taskbar).</summary>
    public const double ShapeSize = 32;

    private const double TileRadius = 8;

    private static readonly ConditionalWeakTable<Palette, ChromeBrushes> Cache = new();
    private static int _style;

    public static IconStyle Style
    {
        get => (IconStyle)Volatile.Read(ref _style);
        set => Volatile.Write(ref _style, (int)value);
    }

    /// <summary>The widgets keep their own look (no shared shape).</summary>
    public static bool Own => Style == IconStyle.Default;

    /// <summary>The shape's rectangle, centered in a widget of the given size.</summary>
    public static Rect Shape(Size area)
    {
        double side = Math.Max(0, Math.Min(ShapeSize, Math.Min(area.Width - 2, area.Height - 4)));
        return new Rect(Math.Round((area.Width - side) / 2), Math.Round((area.Height - side) / 2), side, side);
    }

    /// <summary>Draws the button shape for the current style (nothing for <see cref="IconStyle.Default"/>).</summary>
    public static void Draw(DrawingContext dc, Size area, Palette palette, bool hovered, bool pressed) =>
        Draw(dc, area, palette, Style, hovered, pressed);

    /// <summary>Draws one style's button shape (the settings window's previews use this too).</summary>
    public static void Draw(DrawingContext dc, Size area, Palette palette, IconStyle style, bool hovered, bool pressed)
    {
        if (style == IconStyle.Default || area.Width < 12 || area.Height < 12) return;
        var b = Cache.GetValue(palette, p => new ChromeBrushes(p));
        var shape = Shape(area);
        // Half a pixel in: the 1 DIP outline sits on whole pixels at 100%.
        var outline = new Rect(shape.X + 0.5, shape.Y + 0.5, Math.Max(0, shape.Width - 1), Math.Max(0, shape.Height - 1));
        var center = new Point(shape.X + shape.Width / 2, shape.Y + shape.Height / 2);

        switch (style)
        {
            case IconStyle.Tile:
                dc.DrawRoundedRectangle(pressed ? b.TilePressed : hovered ? b.TileHover : b.Tile, b.TileBorder, outline, TileRadius, TileRadius);
                break;
            case IconStyle.Circle:
                dc.DrawEllipse(pressed ? b.TilePressed : hovered ? b.TileHover : b.Tile, b.TileBorder, center, outline.Width / 2, outline.Height / 2);
                break;
            case IconStyle.Outline:
                dc.DrawRoundedRectangle(pressed ? palette.Pressed : hovered ? palette.Hover : null, hovered ? b.OutlineHover : b.Outline,
                    outline, TileRadius, TileRadius);
                break;
            case IconStyle.Accent:
                dc.DrawRoundedRectangle(pressed ? b.AccentPressed : hovered ? b.AccentHover : b.Accent, b.AccentBorder, outline, TileRadius, TileRadius);
                break;
        }
    }

    /// <summary>The frozen brushes of one palette (made once per theme and accent).</summary>
    private sealed class ChromeBrushes
    {
        public ChromeBrushes(Palette p)
        {
            bool light = p.IsLight;
            // The tile is the toolbar pill's surface (and the taskbar search box's).
            Tile = Solid(light ? 0xB3FFFFFFu : 0x14FFFFFFu);
            TileHover = Solid(light ? 0xF2FFFFFFu : 0x24FFFFFFu);
            TilePressed = Solid(light ? 0x80FFFFFFu : 0x0BFFFFFFu);
            TileBorder = Pen(Solid(light ? 0x17000000u : 0x1AFFFFFFu));
            Outline = Pen(Solid(light ? 0x38000000u : 0x47FFFFFFu));
            OutlineHover = Pen(Solid(light ? 0x5C000000u : 0x70FFFFFFu));

            var accent = p.Normal.Color;
            Accent = Solid(accent, light ? 0x26 : 0x38);
            AccentHover = Solid(accent, light ? 0x3D : 0x55);
            AccentPressed = Solid(accent, light ? 0x1C : 0x26);
            AccentBorder = Pen(Solid(accent, light ? 0x73 : 0x8C));
        }

        public Brush Tile { get; }
        public Brush TileHover { get; }
        public Brush TilePressed { get; }
        public Pen TileBorder { get; }
        public Pen Outline { get; }
        public Pen OutlineHover { get; }
        public Brush Accent { get; }
        public Brush AccentHover { get; }
        public Brush AccentPressed { get; }
        public Pen AccentBorder { get; }

        private static SolidColorBrush Solid(uint argb) =>
            Solid(Color.FromRgb((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb), (byte)(argb >> 24));

        private static SolidColorBrush Solid(Color color, int alpha)
        {
            var b = new SolidColorBrush(Color.FromArgb((byte)alpha, color.R, color.G, color.B));
            b.Freeze();
            return b;
        }

        private static Pen Pen(Brush brush)
        {
            var pen = new Pen(brush, 1);
            pen.Freeze();
            return pen;
        }
    }
}
