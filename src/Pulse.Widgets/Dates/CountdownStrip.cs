using System.Windows;
using System.Windows.Media;
using Pulse.Core.Dates;
using Pulse.Core.Settings;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Theme;

namespace Pulse.Widgets.Dates;

/// <summary>Segoe Fluent Icons glyphs and Hungarian labels for the date countdown.</summary>
public static class CountdownGlyphs
{
    /// <summary>A calendar with a clock: the widget's and the settings page's icon.</summary>
    public const string Glyph = "\uEC92";

    public const string Pin = "\uE718";
    public const string Unpin = "\uE77A";
    public const string Add = "\uE710";
    public const string Delete = "\uE74D";

    /// <summary>The line above the countdown: the name (or date), with "óta" once it has passed.</summary>
    public static string Label(CountdownItem item) => item.Passed ? $"{CountdownText.Label(item)} óta" : CountdownText.Label(item);
}

/// <summary>Widths in DIPs per format, wide enough for 3-digit days; must match the request.</summary>
internal static class CountdownLayout
{
    public const double IconWidth = 36;
    public const double GlyphWidth = 26;

    public static double FullWidth(CountdownFormat format) => format switch
    {
        CountdownFormat.Seconds => 150,
        CountdownFormat.Minutes => 142,
        _ => 108,
    };

    public static double CompactWidth(CountdownFormat format) => format switch
    {
        CountdownFormat.Seconds => 118,
        CountdownFormat.Minutes => 108,
        _ => 86,
    };
}

/// <summary>A calendar glyph, the event's name and the time left; icon size: the largest unit only.</summary>
internal sealed class CountdownStrip : FrameworkElement
{
    public SizeLevel Level { get; set; } = SizeLevel.Full;
    public Palette Palette { get; set; } = Palette.Dark;
    public CountdownSnapshot? State { get; set; }
    public bool Hovered { get; set; }
    public bool Pressed { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        if (State is not { Shown: { } item } s || Level == SizeLevel.Hidden || ActualHeight <= 0) return;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var accent = item.Passed ? Palette.Success : Palette.Normal;
        var area = new Rect(3, 0, Math.Max(0, ActualWidth - 6), ActualHeight);

        if (Level == SizeLevel.Icon)
        {
            if (!IconChrome.Own) IconChrome.Draw(dc, RenderSize, Palette, Hovered, Pressed);
            else if (Hovered) StripDraw.Highlight(dc, Palette, area, ActualHeight, Pressed);
            var (value, unit) = CountdownText.Icon(item.Remaining);
            var number = StripDraw.Text(value, StripDraw.TimeFace, value.Length > 3 ? 10.5 : 13, Palette.Foreground, ppd);
            var units = StripDraw.Text(unit, StripDraw.LabelFace, 9, accent, ppd);
            double total = number.Height + units.Height - 5;
            double top = (ActualHeight - total) / 2;
            dc.DrawText(number, new Point((ActualWidth - number.Width) / 2, top));
            dc.DrawText(units, new Point((ActualWidth - units.Width) / 2, top + number.Height - 5));
            return;
        }

        if (Hovered) StripDraw.Highlight(dc, Palette, area, ActualHeight, Pressed);
        var glyphArea = new Rect(area.Left, 0, CountdownLayout.GlyphWidth, ActualHeight);
        StripDraw.Center(dc, StripDraw.Text(CountdownGlyphs.Glyph, StripDraw.IconFace, 15, accent, ppd), glyphArea);

        var textArea = new Rect(glyphArea.Right + 2, 0, Math.Max(0, area.Right - glyphArea.Right - 4), ActualHeight);
        var format = s.Settings.Format;
        if (Level == SizeLevel.Full)
        {
            var label = StripDraw.Text(CountdownGlyphs.Label(item), StripDraw.LabelFace, 10, Palette.Secondary, ppd, textArea.Width);
            var time = StripDraw.Text(CountdownText.Long(item.Remaining, format), StripDraw.TimeFace, 14, Palette.Foreground, ppd, textArea.Width);
            double total = label.Height + time.Height - 4;
            double top = Math.Max(1, (ActualHeight - total) / 2);
            dc.DrawText(label, new Point(textArea.Left, top));
            dc.DrawText(time, new Point(textArea.Left, top + label.Height - 4));
        }
        else
        {
            var time = StripDraw.Text(CountdownText.Short(item.Remaining, format), StripDraw.TimeFace, 14, Palette.Foreground, ppd, textArea.Width);
            dc.DrawText(time, new Point(textArea.Left, Math.Max(1, (ActualHeight - time.Height) / 2)));
        }
    }
}
