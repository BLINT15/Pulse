using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;

namespace Pulse.App.Settings;

/// <summary>
/// The Windows 11 on/off switch (WPF has none): a 40×20 pill with a sliding knob, with
/// "Be"/"Ki" to its left as in Windows Settings. Colors come from the Fluent theme, so it
/// follows light/dark mode and the accent color. Space and Enter toggle it.
/// </summary>
internal sealed class ToggleSwitch : FrameworkElement
{
    private const double TrackWidth = 40, TrackHeight = 20, LabelGap = 12;

    public static readonly DependencyProperty IsOnProperty = DependencyProperty.Register(
        nameof(IsOn), typeof(bool), typeof(ToggleSwitch),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty OnFillProperty = Brush(nameof(OnFill));
    public static readonly DependencyProperty OnKnobProperty = Brush(nameof(OnKnob));
    public static readonly DependencyProperty OffStrokeProperty = Brush(nameof(OffStroke));
    public static readonly DependencyProperty TextProperty = Brush(nameof(TextBrush));
    public static readonly DependencyProperty HoverFillProperty = Brush(nameof(HoverFill));

    private static DependencyProperty Brush(string name) => DependencyProperty.Register(
        name, typeof(Brush), typeof(ToggleSwitch), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public ToggleSwitch()
    {
        Focusable = true;
        Cursor = Cursors.Hand;
        Height = 32;
        FocusVisualStyle = null;
        SetResourceReference(OnFillProperty, "AccentFillColorDefaultBrush");
        SetResourceReference(OnKnobProperty, "TextOnAccentFillColorPrimaryBrush");
        SetResourceReference(OffStrokeProperty, "ControlStrongStrokeColorDefaultBrush");
        SetResourceReference(TextProperty, "TextFillColorPrimaryBrush");
        SetResourceReference(HoverFillProperty, "ControlAltFillColorTertiaryBrush");
        AutomationProperties.SetName(this, "Kapcsoló");
    }

    /// <summary>Raised when the user flips it (not when <see cref="IsOn"/> is set in code).</summary>
    public event Action<bool>? Toggled;

    public bool IsOn
    {
        get => (bool)GetValue(IsOnProperty);
        set => SetValue(IsOnProperty, value);
    }

    public Brush? OnFill { get => (Brush?)GetValue(OnFillProperty); set => SetValue(OnFillProperty, value); }
    public Brush? OnKnob { get => (Brush?)GetValue(OnKnobProperty); set => SetValue(OnKnobProperty, value); }
    public Brush? OffStroke { get => (Brush?)GetValue(OffStrokeProperty); set => SetValue(OffStrokeProperty, value); }
    public Brush? TextBrush { get => (Brush?)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public Brush? HoverFill { get => (Brush?)GetValue(HoverFillProperty); set => SetValue(HoverFillProperty, value); }

    protected override Size MeasureOverride(Size available) => new(TrackWidth + LabelGap + 22, 32);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // whole area clickable
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        bool on = IsOn;
        double left = ActualWidth - TrackWidth;
        double top = (ActualHeight - TrackHeight) / 2;
        var track = new Rect(left, top, TrackWidth, TrackHeight);

        // "Be" / "Ki" before the switch.
        var label = new FormattedText(on ? "Be" : "Ki", System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI Variable Text, Segoe UI"), 14, TextBrush ?? Brushes.Gray, ppd);
        dc.DrawText(label, new Point(left - LabelGap - label.Width, (ActualHeight - label.Height) / 2));

        bool pressed = IsMouseCaptured;
        double knob = pressed ? 7 : IsMouseOver ? 7 : 6;
        if (on)
        {
            dc.DrawRoundedRectangle(OnFill ?? Brushes.DodgerBlue, null, track, TrackHeight / 2, TrackHeight / 2);
            dc.DrawEllipse(OnKnob ?? Brushes.White, null, new Point(track.Right - TrackHeight / 2, track.Top + TrackHeight / 2), knob, knob);
        }
        else
        {
            var stroke = new Pen(OffStroke ?? Brushes.Gray, 1);
            var inset = new Rect(track.X + 0.5, track.Y + 0.5, track.Width - 1, track.Height - 1);
            dc.DrawRoundedRectangle(IsMouseOver ? HoverFill : null, stroke, inset, (TrackHeight - 1) / 2, (TrackHeight - 1) / 2);
            dc.DrawEllipse(OffStroke ?? Brushes.Gray, null, new Point(track.Left + TrackHeight / 2, track.Top + TrackHeight / 2), knob - 1, knob - 1);
        }

        // Focus ring only when reached with the keyboard (Tab), as in Windows.
        if (IsKeyboardFocused && InputManager.Current.MostRecentInputDevice is KeyboardDevice)
        {
            var focus = new Pen(TextBrush ?? Brushes.Gray, 2);
            dc.DrawRoundedRectangle(null, focus, new Rect(track.X - 3, track.Y - 3, track.Width + 6, track.Height + 6), TrackHeight / 2 + 3, TrackHeight / 2 + 3);
        }
    }

    private void Flip()
    {
        IsOn = !IsOn;
        Toggled?.Invoke(IsOn);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        e.Handled = true;
        Focus();
        CaptureMouse();
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsMouseCaptured) return;
        e.Handled = true;
        bool inside = new Rect(RenderSize).Contains(e.GetPosition(this));
        ReleaseMouseCapture();
        if (inside) Flip();
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is Key.Space or Key.Enter)
        {
            e.Handled = true;
            Flip();
        }
    }

    protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); InvalidateVisual(); }
    protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); InvalidateVisual(); }
    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnGotKeyboardFocus(e); InvalidateVisual(); }
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnLostKeyboardFocus(e); InvalidateVisual(); }
}
