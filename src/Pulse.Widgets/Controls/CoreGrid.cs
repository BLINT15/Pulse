using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Pulse.Sensors.Model;
using Pulse.Widgets.Theme;

namespace Pulse.Widgets.Controls;

/// <summary>
/// Heat map of logical processors: one row of performance-core threads and one of
/// efficiency-core threads (a single row on non-hybrid CPUs). Cell opacity = load.
/// </summary>
public sealed class CoreGrid : FrameworkElement
{
    private const double LabelWidth = 18;
    private const double Gap = 2;
    private const double RowHeight = 14;

    private IReadOnlyList<LogicalCore> _cores = [];
    private IReadOnlyList<double> _values = [];

    public Palette Palette { get; set; } = Palette.Dark;

    public void SetData(IReadOnlyList<LogicalCore> cores, IReadOnlyList<double> values)
    {
        _cores = cores;
        _values = values;
        InvalidateMeasure();
        InvalidateVisual();
    }

    private List<(string Label, List<int> Positions)> Rows()
    {
        var rows = new List<(string, List<int>)>();
        var p = new List<int>();
        var e = new List<int>();
        var u = new List<int>();
        for (int i = 0; i < _cores.Count; i++)
        {
            switch (_cores[i].Kind)
            {
                case CoreKind.Performance: p.Add(i); break;
                case CoreKind.Efficiency: e.Add(i); break;
                default: u.Add(i); break;
            }
        }
        if (p.Count > 0) rows.Add(("P", p));
        if (e.Count > 0) rows.Add(("E", e));
        if (u.Count > 0) rows.Add(("", u));
        return rows;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        int rows = Math.Max(1, Rows().Count);
        return new Size(0, rows * RowHeight + (rows - 1) * Gap);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var rows = Rows();
        if (rows.Count == 0) return;
        double width = ActualWidth;
        int maxCells = rows.Max(r => r.Positions.Count);
        double cell = Math.Max(4, (width - LabelWidth - (maxCells - 1) * Gap) / maxCells);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        for (int r = 0; r < rows.Count; r++)
        {
            double y = r * (RowHeight + Gap);
            var label = new FormattedText(rows[r].Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI Variable Text, Segoe UI"), 11, Palette.Secondary, dpi);
            dc.DrawText(label, new Point(2, y + (RowHeight - label.Height) / 2));

            var positions = rows[r].Positions;
            for (int c = 0; c < positions.Count; c++)
            {
                double value = positions[c] < _values.Count ? _values[positions[c]] : double.NaN;
                var rect = new Rect(LabelWidth + c * (cell + Gap), y, cell, RowHeight);
                dc.DrawRoundedRectangle(Palette.Track, null, rect, 2, 2);
                if (!double.IsNaN(value) && value > 0.5)
                {
                    var brush = Palette.ForLoad(value);
                    dc.PushOpacity(0.25 + 0.75 * Math.Clamp(value / 100, 0, 1));
                    dc.DrawRoundedRectangle(brush, null, rect, 2, 2);
                    dc.Pop();
                }
            }
        }
    }
}
