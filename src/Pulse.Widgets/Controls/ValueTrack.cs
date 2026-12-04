using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Pulse.Widgets.Controls;

/// <summary>
/// A light slider for 0..1 values (volume): drag, click or scroll. Drawn in one OnRender pass
/// in the Windows 11 look (thin track, accent fill, round thumb), without control templates.
/// </summary>
public sealed class ValueTrack : FrameworkElement
{
    private const double ThumbRadius = 8;
    private const double TrackHeight = 4;
    private const double WheelStep = 0.02;

    private double _value;

    /// <summary>Raised while the user drags, clicks or scrolls (not when <see cref="Value"/> is set in code).</summary>
    public event Action<double>? ValueChanging;

    public ValueTrack()
    {
        Height = 24;
        Cursor = Cursors.Hand;
        Focusable = false;
    }

    public Brush Track { get; set; } = Brushes.Gray;

    public Brush Fill { get; set; } = Brushes.DodgerBlue;

    public Brush ThumbOuter { get; set; } = Brushes.DimGray;

    public Pen? ThumbBorder { get; set; }

    public bool IsDragging { get; private set; }

    public double Value
    {
        get => _value;
        set
        {
            double v = Math.Clamp(double.IsFinite(value) ? value : 0, 0, 1);
            if (Math.Abs(v - _value) < 0.0005) return;
            _value = v;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 2 * ThumbRadius) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // hit area
        double left = ThumbRadius, usable = w - 2 * ThumbRadius, mid = h / 2;
        dc.DrawRoundedRectangle(Track, null, new Rect(left, mid - TrackHeight / 2, usable, TrackHeight), 2, 2);
        double x = left + usable * _value;
        if (_value > 0) dc.DrawRoundedRectangle(Fill, null, new Rect(left, mid - TrackHeight / 2, x - left, TrackHeight), 2, 2);
        dc.DrawEllipse(ThumbOuter, ThumbBorder, new Point(x, mid), ThumbRadius, ThumbRadius);
        double inner = IsDragging ? 4 : IsMouseOver ? 5.5 : 4.5;
        dc.DrawEllipse(Fill, null, new Point(x, mid), inner, inner);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        e.Handled = true;
        if (!CaptureMouse()) return;
        IsDragging = true;
        Set(e.GetPosition(this).X);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsDragging) Set(e.GetPosition(this).X);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsDragging) return;
        e.Handled = true;
        Set(e.GetPosition(this).X);
        IsDragging = false;
        ReleaseMouseCapture();
        InvalidateVisual();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        IsDragging = false;
        InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        e.Handled = true;
        Change(Math.Round((_value + Math.Sign(e.Delta) * WheelStep) / WheelStep) * WheelStep);
    }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        InvalidateVisual();
    }

    private void Set(double x)
    {
        double usable = ActualWidth - 2 * ThumbRadius;
        if (usable > 0) Change((x - ThumbRadius) / usable);
    }

    private void Change(double value)
    {
        double before = _value;
        Value = value;
        if (Math.Abs(before - _value) >= 0.0005) ValueChanging?.Invoke(_value);
    }
}
