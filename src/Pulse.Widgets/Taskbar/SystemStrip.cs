using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Pulse.Sensors;
using Pulse.Sensors.Fps;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Theme;

namespace Pulse.Widgets.Taskbar;

/// <summary>
/// Draws the taskbar system meters in a single OnRender pass (cheap: one element, no
/// per-meter visual tree). Layout depends on the size level the layout engine granted.
/// </summary>
internal sealed class SystemStrip : FrameworkElement
{
    // Widths in DIPs; must match SystemWidget.Request.
    public const double FullWidth = 258;
    public const double CompactWidth = 160;
    public const double IconWidth = 40;

    private const double Padding = 8;
    private const double FullMeter = 52;
    private const double FullNet = 62;
    private const double FullGap = 8;
    private const double CompactMeter = 44;
    private const double CompactGap = 6;

    private static readonly Typeface LabelFace = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface ValueFace = new(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface NetFace = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    public SizeLevel Level { get; set; } = SizeLevel.Full;
    public Palette Palette { get; set; } = Palette.Dark;

    public double? Cpu { get; set; }
    public double? Gpu { get; set; }
    public double? Ram { get; set; }
    public double? Down { get; set; }
    public double? Up { get; set; }

    /// <summary>While a game runs: its frame rate takes the network's place.</summary>
    public FrameRateReading? Frames { get; set; }

    /// <summary>Icon size with the shared button style: the shape shows hover and press.</summary>
    public bool Hovered { get; set; }
    public bool Pressed { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        double h = ActualHeight;
        if (h <= 0 || Level == SizeLevel.Hidden) return;
        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        if (Level == SizeLevel.Icon)
        {
            if (IconChrome.Own)
            {
                DrawIconBars(dc, new Rect(Padding, 6, ActualWidth - 2 * Padding, h - 12), 6, 3);
            }
            else
            {
                IconChrome.Draw(dc, RenderSize, Palette, Hovered, Pressed);
                DrawIconBars(dc, Rect.Inflate(IconChrome.Shape(RenderSize), -7, -7), 4, 2);
            }
            return;
        }

        bool full = Level == SizeLevel.Full;
        double meter = full ? FullMeter : CompactMeter;
        double gap = full ? FullGap : CompactGap;
        double x = Padding;
        DrawMeter(dc, x, meter, h, "CPU", Cpu, full, pixelsPerDip); x += meter + gap;
        DrawMeter(dc, x, meter, h, "GPU", Gpu, full, pixelsPerDip); x += meter + gap;
        DrawMeter(dc, x, meter, h, "RAM", Ram, full, pixelsPerDip); x += meter + gap;
        if (full && Frames is { } frames) DrawFrames(dc, x, frames, h, pixelsPerDip);
        else if (full) DrawNet(dc, x, FullNet, h, pixelsPerDip);
    }

    private void DrawMeter(DrawingContext dc, double x, double width, double h, string label, double? value, bool full, double ppd)
    {
        double labelSize = full ? 10 : 9.5;
        double valueSize = full ? 14 : 13;

        var labelText = Text(label, LabelFace, labelSize, Palette.Secondary, ppd);
        var valueText = Text(Format.Percent(value), ValueFace, valueSize, Palette.Foreground, ppd);

        double barHeight = 3;
        double barY = h - 6 - barHeight / 2;
        double contentHeight = labelText.Height + valueText.Height - 4;
        double top = Math.Max(1, (barY - contentHeight) / 2);

        dc.DrawText(labelText, new Point(x, top));
        dc.DrawText(valueText, new Point(x, top + labelText.Height - 4));

        var track = new Rect(x, barY, width, barHeight);
        dc.DrawRoundedRectangle(Palette.Track, null, track, 1.5, 1.5);
        if (value is { } v && v > 0)
        {
            var fill = new Rect(x, barY, Math.Max(barHeight, width * Math.Clamp(v / 100, 0, 1)), barHeight);
            dc.DrawRoundedRectangle(Palette.ForLoad(v), null, fill, 1.5, 1.5);
        }
    }

    private void DrawNet(DrawingContext dc, double x, double width, double h, double ppd)
    {
        var down = Text("↓ " + Format.RateShort(Down ?? 0), NetFace, 11.5, Palette.Foreground, ppd);
        var up = Text("↑ " + Format.RateShort(Up ?? 0), NetFace, 11.5, Palette.Foreground, ppd);
        double total = down.Height + up.Height - 2;
        double top = (h - total) / 2;
        dc.DrawText(down, new Point(x, top));
        dc.DrawText(up, new Point(x, top + down.Height - 2));
        // Tiny colored ticks so up/down are recognizable at a glance.
        dc.DrawRectangle(Palette.Normal, null, new Rect(x - 4, top + 4, 2, down.Height - 8));
        dc.DrawRectangle(Palette.Send, null, new Rect(x - 4, top + down.Height + 2, 2, up.Height - 8));
        _ = width;
    }

    private void DrawFrames(DrawingContext dc, double x, FrameRateReading frames, double h, double ppd)
    {
        var fps = Text($"{frames.Fps:0} FPS", ValueFace, 12.5, Palette.Foreground, ppd);
        var ms = Text($"{Format.Number(frames.FrameTimeMs, 1)} ms", NetFace, 11, Palette.Secondary, ppd);
        double total = fps.Height + ms.Height - 3;
        double top = (h - total) / 2;
        dc.DrawText(fps, new Point(x, top));
        dc.DrawText(ms, new Point(x, top + fps.Height - 3));
    }

    /// <summary>Icon size: CPU, GPU and RAM as three small upright bars, centered in the area.</summary>
    private void DrawIconBars(DrawingContext dc, Rect area, double barWidth, double gap)
    {
        if (area.Width <= 0 || area.Height <= 0) return;
        double maxHeight = area.Height;
        double radius = Math.Min(2, barWidth / 2);
        double x = area.Left + Math.Max(0, (area.Width - (3 * barWidth + 2 * gap)) / 2);
        foreach (var value in new[] { Cpu, Gpu, Ram })
        {
            var track = new Rect(x, area.Top, barWidth, maxHeight);
            dc.DrawRoundedRectangle(Palette.Track, null, track, radius, radius);
            if (value is { } v && v > 0)
            {
                double fillHeight = Math.Max(2, maxHeight * Math.Clamp(v / 100, 0, 1));
                dc.DrawRoundedRectangle(Palette.ForLoad(v), null, new Rect(x, area.Top + maxHeight - fillHeight, barWidth, fillHeight), radius, radius);
            }
            x += barWidth + gap;
        }
    }

    private static FormattedText Text(string text, Typeface face, double size, Brush brush, double ppd) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, brush, ppd);
}
