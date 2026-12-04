using System.Windows;
using System.Windows.Media;

namespace Pulse.Widgets.Controls;

/// <summary>
/// Tiny line chart drawn directly in OnRender (no per-point elements). Call
/// <see cref="SetValues"/> once per second; NaN values mean "no data yet".
/// </summary>
public sealed class Sparkline : FrameworkElement
{
    private float[] _primary = [];
    private float[] _secondary = [];
    private double _max = 100;

    public Brush Stroke { get; set; } = Brushes.DeepSkyBlue;
    public Brush? SecondaryStroke { get; set; }
    public Brush? GridBrush { get; set; }

    /// <summary>Fixed scale (e.g. 100 for percentages). Null = auto-scale to the visible maximum.</summary>
    public double? FixedMax { get; set; } = 100;

    public void SetValues(float[] primary, float[]? secondary = null)
    {
        _primary = primary;
        _secondary = secondary ?? [];
        _max = FixedMax ?? AutoMax(_primary, _secondary);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 2 || h <= 2) return;

        if (GridBrush is not null)
        {
            var pen = new Pen(GridBrush, 1);
            pen.Freeze();
            dc.DrawLine(pen, new Point(0, h - 0.5), new Point(w, h - 0.5));
            dc.DrawLine(pen, new Point(0, h / 2), new Point(w, h / 2));
        }

        Draw(dc, _primary, Stroke, fill: true, w, h);
        if (SecondaryStroke is not null) Draw(dc, _secondary, SecondaryStroke, fill: false, w, h);
    }

    private void Draw(DrawingContext dc, float[] values, Brush stroke, bool fill, double w, double h)
    {
        if (values.Length < 2) return;
        double step = w / (values.Length - 1);
        double max = _max <= 0 ? 1 : _max;

        var line = new StreamGeometry();
        var area = fill ? new StreamGeometry() : null;
        using (var lc = line.Open())
        using (var ac = area?.Open())
        {
            bool started = false;
            double firstX = 0, lastX = 0;
            for (int i = 0; i < values.Length; i++)
            {
                float v = values[i];
                if (float.IsNaN(v)) continue;
                double x = i * step;
                double y = h - Math.Clamp(v / max, 0, 1) * (h - 1) - 0.5;
                if (!started)
                {
                    lc.BeginFigure(new Point(x, y), false, false);
                    ac?.BeginFigure(new Point(x, h), true, true);
                    ac?.LineTo(new Point(x, y), false, false);
                    firstX = x;
                    started = true;
                }
                else
                {
                    lc.LineTo(new Point(x, y), true, true);
                    ac?.LineTo(new Point(x, y), false, false);
                }
                lastX = x;
            }
            if (started) ac?.LineTo(new Point(lastX, h), false, false);
            _ = firstX;
        }
        line.Freeze();

        if (area is not null && stroke is SolidColorBrush solid)
        {
            area.Freeze();
            var c = solid.Color;
            var fillBrush = new SolidColorBrush(Color.FromArgb(0x33, c.R, c.G, c.B));
            fillBrush.Freeze();
            dc.DrawGeometry(fillBrush, null, area);
        }

        var pen = new Pen(stroke, 1.5) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        dc.DrawGeometry(null, pen, line);
    }

    private static double AutoMax(float[] a, float[] b)
    {
        double max = 0;
        foreach (var v in a) if (!float.IsNaN(v) && v > max) max = v;
        foreach (var v in b) if (!float.IsNaN(v) && v > max) max = v;
        return max <= 0 ? 1 : max * 1.15;
    }
}
