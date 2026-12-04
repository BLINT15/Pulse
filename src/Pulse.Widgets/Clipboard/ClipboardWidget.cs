using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Pulse.Core.Clipboard;
using Pulse.Core.Settings;
using Pulse.Taskbar.Hosting;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Taskbar;
using Pulse.Widgets.Theme;

namespace Pulse.Widgets.Clipboard;

/// <summary>
/// A clipboard icon on the taskbar with the number of texts in the history; a click opens the
/// list. It never shows the copied texts themselves on the taskbar (screen sharing, passwords).
/// </summary>
public sealed class ClipboardWidget : IWidgetView, IDisposable
{
    public const string Glyph = "\uE77F"; // Paste (clipboard)
    public const string PausedGlyph = "\uE769";

    public static readonly ModuleRequest Request = new(
        Id: WidgetIds.Clipboard,
        Priority: 25, // tiny (an icon), so it stays until only the media widget is left to shrink
        PreferredZone: ZoneKind.AfterIcons,
        FullDip: ClipboardIcon.WidthDip,
        CompactDip: ClipboardIcon.WidthDip,
        IconDip: ClipboardIcon.WidthDip);

    private readonly WidgetContext _context;
    private readonly ClipboardHistory _history;
    private readonly Action<WidgetActivation> _onOpen;
    private readonly Dispatcher _dispatcher;
    private readonly Border _root;
    private readonly ClipboardIcon _icon;
    private readonly DispatcherTimer _themeTimer;
    private WidgetState? _state;
    private int _scheduled;
    private bool _hovered;
    private bool _pressed;

    private ClipboardWidget(WidgetContext context, ClipboardHistory history, Action<WidgetActivation> onOpen)
    {
        _context = context;
        _history = history;
        _onOpen = onOpen;
        _dispatcher = Dispatcher.CurrentDispatcher;

        _icon = new ClipboardIcon { Palette = Palette.ForTaskbar() };
        _root = new Border { Focusable = false, SnapsToDevicePixels = true, UseLayoutRounding = true, Child = _icon, CornerRadius = new CornerRadius(4) };
        UpdateBackground();
        _root.MouseEnter += (_, _) => { _hovered = true; UpdateBackground(); };
        _root.MouseLeave += (_, _) => { _hovered = false; _pressed = false; UpdateBackground(); };
        _root.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            _pressed = true;
            UpdateBackground();
        };
        _root.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _pressed = false;
            UpdateBackground();
            if (_state is { } s) _onOpen(new WidgetActivation(_context, s.Rect, s.Edge, s.Scale));
        };

        _themeTimer = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) => CheckTheme(), _dispatcher);
        _themeTimer.Start();

        _history.Changed += OnChanged;
        Render();
    }

    public static ModuleDefinition Definition(ClipboardHistory history, Action<WidgetActivation> onOpen) =>
        new(Request, ctx => new ClipboardWidget(ctx, history, onOpen));

    public FrameworkElement Element => _root;

    public void Apply(WidgetState state)
    {
        _state = state;
        _icon.Level = state.Level;
        _icon.InvalidateVisual();
    }

    private void OnChanged(IReadOnlyList<ClipboardEntry> _)
    {
        if (Interlocked.Exchange(ref _scheduled, 1) == 0)
            _dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _scheduled, 0);
                Render();
            }, DispatcherPriority.Normal);
    }

    private void Render()
    {
        _icon.Count = _history.Items.Count;
        _icon.Paused = _history.Paused;
        _icon.InvalidateVisual();
    }

    /// <summary>Hover and press: the widget's own highlight, or the shared button shape (settings: Gombstílus).</summary>
    private void UpdateBackground()
    {
        var palette = _icon.Palette;
        if (IconChrome.Own)
        {
            _root.Background = _pressed ? palette.Pressed : _hovered ? palette.Hover : palette.HitTestable;
            return;
        }
        _root.Background = palette.HitTestable;
        if (_icon.Hovered == _hovered && _icon.Pressed == _pressed) return;
        _icon.Hovered = _hovered;
        _icon.Pressed = _pressed;
        _icon.InvalidateVisual();
    }

    private void CheckTheme()
    {
        var palette = Palette.ForTaskbar();
        if (ReferenceEquals(palette, _icon.Palette)) return;
        _icon.Palette = palette;
        UpdateBackground();
        _icon.InvalidateVisual();
    }

    public void Dispose()
    {
        _themeTimer.Stop();
        _history.Changed -= OnChanged;
    }
}

/// <summary>The clipboard glyph with a small count badge (or a pause mark while recording is paused).</summary>
internal sealed class ClipboardIcon : FrameworkElement
{
    public const double WidthDip = 38;

    private static readonly Typeface IconFace = new(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface BadgeFace = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public SizeLevel Level { get; set; } = SizeLevel.Full;
    public Palette Palette { get; set; } = Palette.Dark;
    public int Count { get; set; }
    public bool Paused { get; set; }
    public bool Hovered { get; set; }
    public bool Pressed { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        if (Level == SizeLevel.Hidden || ActualHeight <= 0) return;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        IconChrome.Draw(dc, RenderSize, Palette, Hovered, Pressed);
        var glyph = new FormattedText(ClipboardWidget.Glyph, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, IconFace, 15,
            Paused ? Palette.Secondary : Palette.Foreground, ppd);
        double gx = (ActualWidth - glyph.Width) / 2 - 2;
        double gy = (ActualHeight - glyph.Height) / 2;
        dc.DrawText(glyph, new Point(gx, gy));

        string? badge = Paused ? ClipboardWidget.PausedGlyph : Count > 0 ? (Count > 99 ? "99" : Count.ToString(CultureInfo.InvariantCulture)) : null;
        if (badge is null) return;
        var text = new FormattedText(badge, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Paused ? IconFace : BadgeFace,
            Paused ? 7 : 8.5, Palette.IsLight ? Brushes.White : Brushes.Black, ppd);
        double w = Math.Max(13, text.Width + 6), h = 13;
        var rect = new Rect(gx + glyph.Width - w / 2 + 1, gy + glyph.Height - h + 1, w, h);
        dc.DrawRoundedRectangle(Paused ? Palette.Secondary : Palette.Normal, null, rect, h / 2, h / 2);
        dc.DrawText(text, new Point(rect.Left + (rect.Width - text.Width) / 2, rect.Top + (rect.Height - text.Height) / 2));
    }
}
