using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Pulse.Core;
using Pulse.Taskbar.Discovery;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Theme;

namespace Pulse.Widgets.Flyouts;

/// <summary>
/// Base of the panels that open from taskbar widgets (main UI thread). Acrylic backdrop,
/// placed next to the widget on its own monitor with the right DPI, sized to its content,
/// dismissed by Esc or by clicking elsewhere. Single use: dismissing closes the window, so its
/// render buffers are released (see <see cref="FlyoutController{T}"/>).
/// </summary>
public abstract partial class FlyoutWindow : Window
{
    protected static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");
    protected static readonly FontFamily DisplayFont = new("Segoe UI Variable Display, Segoe UI");
    protected static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly string _name;
    private readonly double _width;
    private bool _backdrop;
    private bool _closing;
    private bool _updating;
    private RectPx _anchor;
    private TaskbarEdge _edge;

    protected FlyoutWindow(string name, string title, double width)
    {
        _name = name;
        _width = width;
        Palette = Palette.ForPanels();

        Title = title;
        WindowStyle = WindowStyle.ToolWindow; // keeps it out of Alt+Tab
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.Manual;
        Width = width;
        Height = 400;
        Background = Brushes.Transparent;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            GlassFrameThickness = new Thickness(-1),
            ResizeBorderThickness = new Thickness(0),
            UseAeroCaptionButtons = false,
        });

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            // No system menu means DWM draws no caption buttons on the extended glass frame.
            SetWindowLongPtr(hwnd, GWL_STYLE, GetWindowLongPtr(hwnd, GWL_STYLE) & ~WS_SYSMENU);
            _backdrop = Backdrop.Apply(hwnd, dark: !Palette.IsLight);
            if (!_backdrop) Background = Palette.SolidFlyoutBackground;
            Log.Info($"{_name} flyout created (acrylic backdrop: {_backdrop})");
        };
        Deactivated += (_, _) => HideFlyout();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) HideFlyout();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && !_closing) SetUpdating(true);
            else SetUpdating(false);
        };
        Closed += (_, _) => SetUpdating(false);
    }

    protected Palette Palette { get; }

    /// <summary>Fill the content with the latest data right before it is measured and shown.</summary>
    protected virtual void BeforeShow() { }

    /// <summary>Subscribe to live data (called once when shown).</summary>
    protected abstract void StartUpdates();

    /// <summary>Unsubscribe (called once when hidden or closed).</summary>
    protected abstract void StopUpdates();

    public void ShowAt(RectPx anchor, TaskbarEdge edge)
    {
        _anchor = anchor;
        _edge = edge;
        var area = MonitorAreas.FromRect(anchor);
        var hwnd = new WindowInteropHelper(this).EnsureHandle();

        // Move onto the target monitor first so WPF switches to that monitor's DPI...
        SetWindowPos(hwnd, 0, area.WorkArea.Left + 16, area.WorkArea.Top + 16, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        BeforeShow();

        // ...then size to content and place it in physical pixels.
        var rect = Fit(hwnd, area);

        Show();
        Activate();
        Log.Info($"{_name} flyout opened at {rect} on {area.Name} ({area.Dpi} dpi), active={IsActive}");
    }

    /// <summary>The content changed its height (a section opened or closed): size and place the open flyout again.</summary>
    protected void Refit()
    {
        if (!IsVisible || _closing) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0) return;
        Fit(hwnd, MonitorAreas.FromRect(_anchor));
    }

    private RectPx Fit(nint hwnd, MonitorAreas.MonitorArea area)
    {
        var content = (FrameworkElement)Content;
        content.Measure(new Size(_width, double.PositiveInfinity));
        double heightDip = Math.Ceiling(content.DesiredSize.Height);
        int widthPx = (int)Math.Round(_width * area.Scale);
        int heightPx = (int)Math.Round(heightDip * area.Scale);
        var rect = FlyoutPlacement.Compute(_anchor, _edge, area.WorkArea, widthPx, heightPx, (int)Math.Round(12 * area.Scale));
        Width = rect.Width / area.Scale;
        Height = rect.Height / area.Scale;
        SetWindowPos(hwnd, HWND_TOPMOST, rect.Left, rect.Top, rect.Width, rect.Height, SWP_NOACTIVATE);
        return rect;
    }

    /// <summary>Dismiss the flyout. Closing is deferred: this may run inside Deactivated.</summary>
    public void HideFlyout()
    {
        if (_closing) return;
        _closing = true;
        Dispatcher.BeginInvoke(Close, DispatcherPriority.Normal);
    }

    private void SetUpdating(bool on)
    {
        if (on == _updating) return;
        _updating = on;
        if (on) StartUpdates();
        else StopUpdates();
    }

    // ---- building blocks for the content ---------------------------------------------------

    protected static TextBlock Text(string text, double size, FontWeight weight, Brush brush, FontFamily? font = null) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = weight,
        Foreground = brush,
        FontFamily = font ?? TextFont,
    };

    protected TextBlock Small(string text)
    {
        var t = Text(text, 11.5, FontWeights.Normal, Palette.Secondary);
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        return t;
    }

    /// <summary>A secondary note that wraps instead of being cut off.</summary>
    protected TextBlock Note(string text)
    {
        var t = Text(text, 11.5, FontWeights.Normal, Palette.Secondary);
        t.TextWrapping = TextWrapping.Wrap;
        return t;
    }

    protected Border Card(params UIElement[] children)
    {
        var panel = new StackPanel();
        foreach (var child in children) panel.Children.Add(child);
        return new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = Palette.CardBackground,
            BorderBrush = Palette.CardBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 12),
            Margin = new Thickness(0, 0, 0, 8),
            Child = panel,
        };
    }

    /// <summary>A flat button: text, or an icon glyph from Segoe Fluent Icons.</summary>
    protected Border FlyoutButton(string text, Action onClick, Thickness? margin = null, bool icon = false, double size = 12.5)
    {
        var label = Text(text, size, FontWeights.Normal, Palette.Foreground, icon ? IconFont : null);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.VerticalAlignment = VerticalAlignment.Center;
        var border = new Border
        {
            CornerRadius = new CornerRadius(4),
            Background = icon ? Palette.HitTestable : Palette.CardBackground,
            BorderBrush = icon ? null : Palette.CardBorder,
            BorderThickness = new Thickness(icon ? 0 : 1),
            Padding = icon ? new Thickness(10, 8, 10, 8) : new Thickness(10, 5, 10, 6),
            Margin = margin ?? new Thickness(0),
            Cursor = Cursors.Hand,
            Child = label,
        };
        var normal = border.Background;
        border.MouseEnter += (_, _) => border.Background = Palette.Hover;
        border.MouseLeave += (_, _) => border.Background = normal;
        border.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            onClick();
        };
        return border;
    }

    // ---- interop ---------------------------------------------------------------------------

    private const int GWL_STYLE = -16;
    private const nint WS_SYSMENU = 0x00080000;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private static readonly nint HWND_TOPMOST = -1;

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(nint hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
}
