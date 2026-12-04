using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Pulse.Taskbar.Layout;

namespace Pulse.Taskbar.Hosting;

/// <summary>
/// The root of a widget window: the widget itself, and the separator line in the gap before it
/// when the layout gave it one (<see cref="ModulePlacement.Separator"/>). The window covers both;
/// the widget is arranged into exactly its own rectangle, so it never notices the gap.
/// </summary>
internal sealed class WidgetFrame : Decorator
{
    /// <summary>The line's length, as a share of the widget's height (width on a vertical taskbar).</summary>
    private const double LineLength = 0.6;

    private Rect _content = Rect.Empty; // DIPs, relative to the window
    private Rect _band = Rect.Empty;    // the separator gap, DIPs, relative to the window
    private bool _horizontal = true;
    private double _pixel = 1;          // one device pixel in DIPs
    private Color _color;
    private Brush? _line;

    public WidgetFrame(FrameworkElement content)
    {
        Child = content;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
    }

    /// <summary>Taskbar UI thread: where the widget and its separator sit within the window.</summary>
    public void Place(ModulePlacement placement, double scale, TaskbarEdge edge, Color color)
    {
        var window = placement.Window;
        Rect Local(RectPx r) => r.IsEmpty
            ? Rect.Empty
            : new Rect((r.Left - window.Left) / scale, (r.Top - window.Top) / scale, r.Width / scale, r.Height / scale);

        var content = Local(placement.Rect);
        var band = Local(placement.Separator);
        bool horizontal = edge.IsHorizontal();
        bool moved = content != _content || band != _band || horizontal != _horizontal || Math.Abs(_pixel - 1 / scale) > 1e-9;
        if (horizontal != _horizontal) _line = null; // the fade runs along the line
        _content = content;
        _band = band;
        _horizontal = horizontal;
        _pixel = 1 / scale;
        bool recolored = SetColor(color); // first: a new frame has no line brush yet
        if (moved) InvalidateArrange();
        if (moved || recolored) InvalidateVisual();
    }

    /// <summary>A new color (the taskbar switched between light and dark). True when it changed.</summary>
    public bool SetColor(Color color)
    {
        if (_line is not null && color == _color) return false;
        _color = color;
        var transparent = Color.FromArgb(0, color.R, color.G, color.B);
        // Fades in and out at the ends: a hairline that does not look cut off.
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = _horizontal ? new Point(0, 1) : new Point(1, 0),
            GradientStops =
            {
                new GradientStop(transparent, 0),
                new GradientStop(color, 0.3),
                new GradientStop(color, 0.7),
                new GradientStop(transparent, 1),
            },
        };
        brush.Freeze();
        _line = brush;
        return true;
    }

    protected override Size MeasureOverride(Size constraint)
    {
        Child?.Measure(_content.IsEmpty ? constraint : _content.Size);
        return constraint.Width is double.PositiveInfinity || constraint.Height is double.PositiveInfinity ? default : constraint;
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        Child?.Arrange(_content.IsEmpty ? new Rect(arrangeSize) : _content);
        return arrangeSize;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_band.IsEmpty || _line is null) return;
        if (_horizontal)
        {
            // A vertical line, one device pixel wide, on a whole pixel in the middle of the gap.
            double x = Math.Floor((_band.Left + _band.Width / 2) / _pixel) * _pixel;
            double length = _band.Height * LineLength;
            dc.DrawRectangle(_line, null, new Rect(x, _band.Top + (_band.Height - length) / 2, _pixel, length));
        }
        else
        {
            double y = Math.Floor((_band.Top + _band.Height / 2) / _pixel) * _pixel;
            double length = _band.Width * LineLength;
            dc.DrawRectangle(_line, null, new Rect(_band.Left + (_band.Width - length) / 2, y, length, _pixel));
        }
    }

    /// <summary>The line is decoration: clicks on it go to the taskbar (the widget itself still hit-tests).</summary>
    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) => null;
}
