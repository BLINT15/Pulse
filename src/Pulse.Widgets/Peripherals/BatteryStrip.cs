using System.Windows;
using System.Windows.Media;
using Pulse.Core.Settings;
using Pulse.Sensors.Peripherals;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Theme;

namespace Pulse.Widgets.Peripherals;

/// <summary>What tells the battery widgets apart: widget id, glyph, names and the panel's texts.</summary>
/// <param name="LogName">The flyout's name in the log ("Mouse").</param>
/// <param name="NoneText">The panel's text before the device has ever answered.</param>
/// <param name="Note">The panel's note on how it is read.</param>
public sealed record BatteryLook(string Id, string Glyph, string FallbackName, string Title, string LogName, string NoneText, string Note, int Priority)
{
    public static BatteryLook Mouse { get; } = new(WidgetIds.Mouse, "\uE962", "Egér", "Egér akkumulátora", "Mouse",
        "Még nem válaszolt Logitech vezeték nélküli egér. Ha alszik, mozdítsd meg: a vevőn keresztül pár másodperc alatt jelentkezik.",
        "Percenként frissül.",
        Priority: 24); // small: it shrinks after the system widget, before the countdown and the media widget

    public static BatteryLook Headset { get; } = new(WidgetIds.Headset, "\uE95B", "Fejhallgató", "Fejhallgató akkumulátora", "Headset",
        "A fejhallgató még nem válaszolt. Kapcsold be: a vevőn keresztül negyed percen belül jelentkezik.",
        "Percenként frissül. A töltést a fejhallgató nem jelzi.",
        Priority: 23); // just before the mouse
}

/// <summary>Segoe Fluent Icons glyphs, Hungarian texts and colors of the battery widgets.</summary>
public static class BatteryText
{
    public const string Charging = "\uE945";

    /// <summary>How much the whole widget fades while the device does not answer (the last value stays).</summary>
    public const double AsleepOpacity = 0.45;

    public static string Name(BatteryState s, BatteryLook look) => s.Name ?? look.FallbackName;

    /// <summary>"99%"; "~60%" for an estimate if <paramref name="markEstimate"/>; "–" without a reading.</summary>
    public static string Percent(BatteryState s, bool markEstimate = true) =>
        s.Battery is { } b ? $"{(b.Estimated && markEstimate ? "~" : "")}{b.Percent}%" : "–";

    /// <summary>The number's color: yellow below 20%, red below 10%.</summary>
    public static Brush LevelBrush(BatteryLevel level, Palette p, Brush normal) => level switch
    {
        BatteryLevel.Critical => p.Critical,
        BatteryLevel.Low => p.Warning,
        _ => normal,
    };

    /// <summary>The charging state in words; null when the device does not tell.</summary>
    public static string? Charge(ChargeState charge) => charge switch
    {
        ChargeState.Charging => "Töltődik",
        ChargeState.Full => "Feltöltve",
        ChargeState.Discharging => "Akkumulátorról",
        _ => null,
    };
}

/// <summary>Widths in DIPs; must match the request.</summary>
internal static class BatteryLayout
{
    public const double FullWidth = 84;
    public const double CompactWidth = 70;
    public const double IconWidth = 36;
    public const double GlyphWidth = 22;
}

/// <summary>
/// A device glyph and the percentage (full size: the device's name above it). Yellow below 20%,
/// red below 10%; a small lightning bolt while charging; faded while the device does not answer.
/// </summary>
internal sealed class BatteryStrip : FrameworkElement
{
    public required BatteryLook Look { get; init; }
    public SizeLevel Level { get; set; } = SizeLevel.Full;
    public Palette Palette { get; set; } = Palette.Dark;
    public BatteryState? State { get; set; }
    public bool Hovered { get; set; }
    public bool Pressed { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        if (State is not { Battery: { } battery } s || Level == SizeLevel.Hidden || ActualHeight <= 0) return;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var number = BatteryText.LevelBrush(s.Level, Palette, Palette.Foreground);
        var accent = BatteryText.LevelBrush(s.Level, Palette, Palette.Normal);
        bool charging = battery.Charge == ChargeState.Charging;
        var area = new Rect(3, 0, Math.Max(0, ActualWidth - 6), ActualHeight);

        if (Level == SizeLevel.Icon)
        {
            if (!IconChrome.Own) IconChrome.Draw(dc, RenderSize, Palette, Hovered, Pressed);
            else if (Hovered) StripDraw.Highlight(dc, Palette, area, ActualHeight, Pressed);
            if (!s.Online) dc.PushOpacity(BatteryText.AsleepOpacity);
            var value = StripDraw.Text(battery.Percent.ToString(), StripDraw.TimeFace, battery.Percent >= 100 ? 11.5 : 13, number, ppd);
            var unit = charging
                ? StripDraw.Text(BatteryText.Charging, StripDraw.IconFace, 9, Palette.Success, ppd)
                : StripDraw.Text("%", StripDraw.LabelFace, 9, accent, ppd);
            double total = value.Height + unit.Height - 5;
            double top = (ActualHeight - total) / 2;
            dc.DrawText(value, new Point((ActualWidth - value.Width) / 2, top));
            dc.DrawText(unit, new Point((ActualWidth - unit.Width) / 2, top + value.Height - 5));
            if (!s.Online) dc.Pop();
            return;
        }

        if (Hovered) StripDraw.Highlight(dc, Palette, area, ActualHeight, Pressed);
        if (!s.Online) dc.PushOpacity(BatteryText.AsleepOpacity);

        var glyphArea = new Rect(area.Left, 0, BatteryLayout.GlyphWidth, ActualHeight);
        var glyph = StripDraw.Text(Look.Glyph, StripDraw.IconFace, 15, accent, ppd);
        StripDraw.Center(dc, glyph, glyphArea);
        if (charging)
        {
            // A small bolt at the glyph's lower right corner, mostly beside it.
            var bolt = StripDraw.Text(BatteryText.Charging, StripDraw.IconFace, 9, Palette.Success, ppd);
            double gx = glyphArea.Left + (glyphArea.Width + glyph.Width) / 2 - bolt.Width / 3;
            double gy = (ActualHeight + glyph.Height) / 2 - bolt.Height;
            dc.DrawText(bolt, new Point(gx, gy));
        }

        var textArea = new Rect(glyphArea.Right + 3, 0, Math.Max(0, area.Right - glyphArea.Right - 4), ActualHeight);
        // The panel says whether it is an estimate; here the number has to fit.
        var percent = StripDraw.Text(BatteryText.Percent(s, markEstimate: false), StripDraw.TimeFace, 14, number, ppd, textArea.Width);
        if (Level == SizeLevel.Full)
        {
            var label = StripDraw.Text(BatteryText.Name(s, Look), StripDraw.LabelFace, 10, Palette.Secondary, ppd, textArea.Width);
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
