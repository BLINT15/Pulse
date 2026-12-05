using System.Windows;
using System.Windows.Media;
using Pulse.Sensors.Peripherals;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Theme;

namespace Pulse.Widgets.Peripherals;

/// <summary>Segoe Fluent Icons glyphs, Hungarian texts and colors of the mouse battery.</summary>
public static class MouseText
{
    public const string Glyph = "";
    public const string Charging = "";

    /// <summary>How much the whole widget fades while the mouse does not answer (the last value stays).</summary>
    public const double AsleepOpacity = 0.45;

    public static string Name(MouseBatteryState s) => s.Name ?? "Egér";

    /// <summary>"99%"; "~60%" for an estimate if <paramref name="markEstimate"/>; "–" without a reading.</summary>
    public static string Percent(MouseBatteryState s, bool markEstimate = true) =>
        s.Battery is { } b ? $"{(b.Estimated && markEstimate ? "~" : "")}{b.Percent}%" : "–";

    /// <summary>The number's color: yellow below 20%, red below 10%.</summary>
    public static Brush LevelBrush(BatteryLevel level, Palette p, Brush normal) => level switch
    {
        BatteryLevel.Critical => p.Critical,
        BatteryLevel.Low => p.Warning,
        _ => normal,
    };

    public static string Charge(ChargeState charge) => charge switch
    {
        ChargeState.Charging => "Töltődik",
        ChargeState.Full => "Feltöltve",
        _ => "Akkumulátorról",
    };
}

/// <summary>Widths in DIPs; must match the request.</summary>
internal static class MouseLayout
{
    public const double FullWidth = 84;
    public const double CompactWidth = 70;
    public const double IconWidth = 36;
    public const double GlyphWidth = 22;
}

/// <summary>
/// A mouse glyph and the percentage (full size: the mouse's name above it). Yellow below 20%,
/// red below 10%; a small lightning bolt while charging; faded while the mouse does not answer.
/// </summary>
internal sealed class MouseStrip : FrameworkElement
{
    public SizeLevel Level { get; set; } = SizeLevel.Full;
    public Palette Palette { get; set; } = Palette.Dark;
    public MouseBatteryState? State { get; set; }
    public bool Hovered { get; set; }
    public bool Pressed { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        if (State is not { Battery: { } battery } s || Level == SizeLevel.Hidden || ActualHeight <= 0) return;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var number = MouseText.LevelBrush(s.Level, Palette, Palette.Foreground);
        var accent = MouseText.LevelBrush(s.Level, Palette, Palette.Normal);
        bool charging = battery.Charge == ChargeState.Charging;
        var area = new Rect(3, 0, Math.Max(0, ActualWidth - 6), ActualHeight);

        if (Level == SizeLevel.Icon)
        {
            if (!IconChrome.Own) IconChrome.Draw(dc, RenderSize, Palette, Hovered, Pressed);
            else if (Hovered) StripDraw.Highlight(dc, Palette, area, ActualHeight, Pressed);
            if (!s.Online) dc.PushOpacity(MouseText.AsleepOpacity);
            var value = StripDraw.Text(battery.Percent.ToString(), StripDraw.TimeFace, battery.Percent >= 100 ? 11.5 : 13, number, ppd);
            var unit = charging
                ? StripDraw.Text(MouseText.Charging, StripDraw.IconFace, 9, Palette.Success, ppd)
                : StripDraw.Text("%", StripDraw.LabelFace, 9, accent, ppd);
            double total = value.Height + unit.Height - 5;
            double top = (ActualHeight - total) / 2;
            dc.DrawText(value, new Point((ActualWidth - value.Width) / 2, top));
            dc.DrawText(unit, new Point((ActualWidth - unit.Width) / 2, top + value.Height - 5));
            if (!s.Online) dc.Pop();
            return;
        }

        if (Hovered) StripDraw.Highlight(dc, Palette, area, ActualHeight, Pressed);
        if (!s.Online) dc.PushOpacity(MouseText.AsleepOpacity);

        var glyphArea = new Rect(area.Left, 0, MouseLayout.GlyphWidth, ActualHeight);
        var glyph = StripDraw.Text(MouseText.Glyph, StripDraw.IconFace, 15, accent, ppd);
        StripDraw.Center(dc, glyph, glyphArea);
        if (charging)
        {
            // A small bolt at the mouse's lower right corner, mostly beside it.
            var bolt = StripDraw.Text(MouseText.Charging, StripDraw.IconFace, 9, Palette.Success, ppd);
            double gx = glyphArea.Left + (glyphArea.Width + glyph.Width) / 2 - bolt.Width / 3;
            double gy = (ActualHeight + glyph.Height) / 2 - bolt.Height;
            dc.DrawText(bolt, new Point(gx, gy));
        }

        var textArea = new Rect(glyphArea.Right + 3, 0, Math.Max(0, area.Right - glyphArea.Right - 4), ActualHeight);
        // The panel says whether it is an estimate; here the number has to fit.
        var percent = StripDraw.Text(MouseText.Percent(s, markEstimate: false), StripDraw.TimeFace, 14, number, ppd, textArea.Width);
        if (Level == SizeLevel.Full)
        {
            var label = StripDraw.Text(MouseText.Name(s), StripDraw.LabelFace, 10, Palette.Secondary, ppd, textArea.Width);
            double total = label.Height + percent.Height - 4;
            double top = Math.Max(1, (ActualHeight - total) / 2);
            dc.DrawText(label, new Point(textArea.Left, top));
            dc.DrawText(percent, new Point(textArea.Left, top + label.Height - 4));
        }
        else
        {
            dc.DrawText(percent, new Point(textArea.Left, Math.Max(1, (ActualHeight - percent.Height) / 2)));
        }
        if (!s.Online) dc.Pop();
    }
}
