using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Pulse.Widgets.Theme;

/// <summary>Drawing helpers shared by the clock widgets (Pomodoro, stopwatch, countdown).</summary>
internal static class StripDraw
{
    public static readonly Typeface TimeFace = new(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    public static readonly Typeface LabelFace = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    public static readonly Typeface IconFace = new(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    /// <summary>One line of text; with <paramref name="maxWidth"/> it is cut with an ellipsis.</summary>
    public static FormattedText Text(string text, Typeface face, double size, Brush brush, double ppd, double maxWidth = 0)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, brush, ppd);
        if (maxWidth > 0)
        {
            ft.MaxTextWidth = maxWidth;
            ft.MaxLineCount = 1;
            ft.Trimming = TextTrimming.CharacterEllipsis;
        }
        return ft;
    }

    public static void Center(DrawingContext dc, FormattedText text, Rect area) =>
        dc.DrawText(text, new Point(area.Left + (area.Width - text.Width) / 2, area.Top + (area.Height - text.Height) / 2));

    /// <summary>The hover (or pressed) background of a part of a widget <paramref name="height"/> DIPs high.</summary>
    public static void Highlight(DrawingContext dc, Palette palette, Rect area, double height, bool pressed)
    {
        var r = new Rect(area.X, 4, area.Width, Math.Max(0, height - 8));
        dc.DrawRoundedRectangle(pressed ? palette.Pressed : palette.Hover, null, r, 4, 4);
    }

    /// <summary>A ring around the middle of <paramref name="area"/> that fills up clockwise from the top.</summary>
    public static void Ring(DrawingContext dc, Rect area, double progress, Brush track, Brush accent)
    {
        double radius = Math.Min(area.Width, area.Height) / 2 - 7;
        if (radius < 4) return;
        var center = new Point(area.Left + area.Width / 2, area.Top + area.Height / 2);
        dc.DrawEllipse(null, new Pen(track, 2.5), center, radius, radius);
        if (progress <= 0) return;
        var pen = new Pen(accent, 2.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (progress >= 0.999)
        {
            dc.DrawEllipse(null, pen, center, radius, radius);
            return;
        }
        double angle = progress * 2 * Math.PI;
        var start = new Point(center.X, center.Y - radius);
        var end = new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle));
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(start, false, false);
            ctx.ArcTo(end, new Size(radius, radius), 0, progress > 0.5, SweepDirection.Clockwise, true, false);
        }
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    /// <summary>The progress line along the bottom of a text column, and its y (for the text above it).</summary>
    public static double BarY(double height) => height - 6 - BarHeight / 2;

    public const double BarHeight = 3;

    public static void Bar(DrawingContext dc, Palette palette, Rect text, double height, double progress, Brush accent)
    {
        double y = BarY(height);
        var track = new Rect(text.Left, y, Math.Max(0, text.Width - 2), BarHeight);
        dc.DrawRoundedRectangle(palette.Track, null, track, 1.5, 1.5);
        if (progress > 0)
            dc.DrawRoundedRectangle(accent, null, new Rect(track.X, y, Math.Max(BarHeight, track.Width * Math.Min(1, progress)), BarHeight), 1.5, 1.5);
    }
}
