using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Pulse.Core.Settings;
using Pulse.Core.Tools;
using Pulse.Taskbar.Hosting;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Taskbar;
using Pulse.Widgets.Theme;

namespace Pulse.Widgets.Tools;

/// <summary>
/// The toolbar on the taskbar: a pill-shaped "Eszköztár" button (the same shape as the Windows
/// search box on the other side of Start); a click opens the small tools. While a tool works in
/// the background (a download), the pill fills up from the left; when space is short only the
/// icon stays, with a progress ring around it.
/// </summary>
public sealed class ToolsWidget : IWidgetView, IDisposable
{
    public const string Glyph = "\uE90F"; // Repair (wrench)
    public const string Label = "Eszköztár";

    public static readonly ModuleRequest Request = new(
        Id: WidgetIds.Tools,
        Priority: 22, // the label goes before the bigger widgets shrink; the icon stays long
        PreferredZone: ZoneKind.AfterIcons,
        FullDip: ToolsButton.FullWidthDip,
        CompactDip: ToolsButton.IconWidthDip,
        IconDip: ToolsButton.IconWidthDip);

    private readonly WidgetContext _context;
    private readonly IToolProgress? _activity;
    private readonly Action<WidgetActivation> _onOpen;
    private readonly Dispatcher _dispatcher;
    private readonly Border _root;
    private readonly ToolsButton _button;
    private readonly DispatcherTimer _themeTimer;
    private WidgetState? _state;
    private int _scheduled;

    private ToolsWidget(WidgetContext context, IToolProgress? activity, Action<WidgetActivation> onOpen)
    {
        _context = context;
        _activity = activity;
        _onOpen = onOpen;
        _dispatcher = Dispatcher.CurrentDispatcher;

        _button = new ToolsButton { Palette = Palette.ForTaskbar() };
        // The pill draws its own hover and pressed states; the root only has to receive the clicks.
        _root = new Border { Focusable = false, SnapsToDevicePixels = true, UseLayoutRounding = true, Child = _button };
        _root.Background = _button.Palette.HitTestable;
        _root.ToolTip = Label;
        _root.MouseEnter += (_, _) => SetState(hovered: true, pressed: false);
        _root.MouseLeave += (_, _) => SetState(hovered: false, pressed: false);
        _root.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            SetState(hovered: true, pressed: true);
        };
        _root.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SetState(hovered: _root.IsMouseOver, pressed: false);
            if (_state is { } s) _onOpen(new WidgetActivation(_context, s.Rect, s.Edge, s.Scale));
        };

        _themeTimer = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) => CheckTheme(), _dispatcher);
        _themeTimer.Start();

        if (_activity is not null) _activity.ProgressChanged += OnProgress;
        Render();
    }

    public static ModuleDefinition Definition(IToolProgress? activity, Action<WidgetActivation> onOpen) =>
        new(Request, ctx => new ToolsWidget(ctx, activity, onOpen));

    public FrameworkElement Element => _root;

    public void Apply(WidgetState state)
    {
        _state = state;
        _button.Level = state.Level;
        _button.InvalidateVisual();
    }

    private void SetState(bool hovered, bool pressed)
    {
        if (_button.Hovered == hovered && _button.Pressed == pressed) return;
        _button.Hovered = hovered;
        _button.Pressed = pressed;
        _button.InvalidateVisual();
    }

    /// <summary>Any thread, many times a second during a download: one repaint per dispatcher turn.</summary>
    private void OnProgress()
    {
        if (Interlocked.Exchange(ref _scheduled, 1) == 0)
            _dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _scheduled, 0);
                Render();
            }, DispatcherPriority.Background);
    }

    private void Render()
    {
        var progress = _activity?.OverallProgress;
        if (progress == _button.Progress) return;
        _button.Progress = progress;
        _root.ToolTip = progress is { } p ? $"{Label} – letöltés: {p * 100:0}%" : Label;
        _button.InvalidateVisual();
    }

    private void CheckTheme()
    {
        var palette = Palette.ForTaskbar();
        if (ReferenceEquals(palette, _button.Palette)) return;
        _button.Palette = palette;
        _root.Background = palette.HitTestable;
        _button.InvalidateVisual();
    }

    public void Dispose()
    {
        _themeTimer.Stop();
        if (_activity is not null) _activity.ProgressChanged -= OnProgress;
    }
}

/// <summary>
/// The pill: subtle fill and hairline border like the taskbar's search box, an icon in the accent
/// gradient (blue to violet) and the label. Hover: lighter, with a gradient border.
/// </summary>
internal sealed class ToolsButton : FrameworkElement
{
    public const double FullWidthDip = 112;
    public const double IconWidthDip = 40;
    private const double PillHeight = 32;
    private const double IconSize = 15;
    private const double LabelSize = 12;
    private const double IconLabelGap = 7;

    private static readonly Typeface IconFace = new(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface LabelFace = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly ConditionalWeakTable<Palette, PillStyle> Styles = new();

    public SizeLevel Level { get; set; } = SizeLevel.Full;
    public Palette Palette { get; set; } = Palette.Dark;
    public double? Progress { get; set; }
    public bool Hovered { get; set; }
    public bool Pressed { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        // The window starts tiny before the first layout: nothing to draw yet.
        if (Level == SizeLevel.Hidden || ActualHeight < 12 || ActualWidth < 12) return;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var style = Styles.GetValue(Palette, p => new PillStyle(p));

        // Icon only, in the shared button style (settings: Gombstílus) instead of the small pill.
        if (!(Level == SizeLevel.Full && ActualWidth >= FullWidthDip - 1) && !IconChrome.Own)
        {
            IconChrome.Draw(dc, RenderSize, Palette, Hovered, Pressed);
            var shape = IconChrome.Shape(RenderSize);
            var center = new Point(shape.X + shape.Width / 2, shape.Y + shape.Height / 2);
            if (Progress is { } working) DrawRing(dc, style, center, shape.Width / 2 - 4, working);
            var glyph = Glyph(Progress is null ? IconSize : IconSize - 3, style, ppd);
            dc.DrawText(glyph, new Point(center.X - glyph.Width / 2, center.Y - glyph.Height / 2));
            return;
        }

        double height = Math.Min(PillHeight, ActualHeight - 4);
        var pill = new Rect(0.5, Math.Round((ActualHeight - height) / 2) + 0.5, ActualWidth - 1, height - 1);
        double radius = pill.Height / 2;
        var fill = Pressed ? style.PressedFill : Hovered ? style.HoverFill : style.Fill;
        dc.DrawRoundedRectangle(fill, Hovered ? style.AccentBorder : style.Border, pill, radius, radius);

        double middle = pill.Y + pill.Height / 2;
        bool withLabel = Level == SizeLevel.Full && ActualWidth >= FullWidthDip - 1;
        if (!withLabel)
        {
            // Icon only; while working, a ring around a smaller icon.
            var center = new Point(ActualWidth / 2, middle);
            if (Progress is { } ring) DrawRing(dc, style, center, radius - 4, ring);
            var small = Glyph(Progress is null ? IconSize : IconSize - 3, style, ppd);
            dc.DrawText(small, new Point(center.X - small.Width / 2, center.Y - small.Height / 2));
            return;
        }

        // Download progress: the pill fills up from the left.
        if (Progress is { } progress)
        {
            dc.PushClip(new RectangleGeometry(pill, radius, radius));
            dc.DrawRectangle(style.ProgressFill, null, new Rect(pill.X, pill.Y, pill.Width * Math.Clamp(progress, 0, 1), pill.Height));
            dc.Pop();
        }

        var icon = Glyph(IconSize, style, ppd);
        var label = new FormattedText(ToolsWidget.Label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, LabelFace,
            LabelSize, Palette.Foreground, ppd);
        double content = icon.Width + IconLabelGap + label.Width;
        double x = Math.Round((ActualWidth - content) / 2);
        dc.DrawText(icon, new Point(x, Math.Round(middle - icon.Height / 2)));
        dc.DrawText(label, new Point(x + icon.Width + IconLabelGap, Math.Round(middle - label.Height / 2)));
    }

    private static FormattedText Glyph(double size, PillStyle style, double ppd) =>
        new(ToolsWidget.Glyph, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, IconFace, size, style.IconBrush, ppd);

    private static void DrawRing(DrawingContext dc, PillStyle style, Point center, double radius, double progress)
    {
        if (radius < 4) return;
        dc.DrawEllipse(null, style.RingTrack, center, radius, radius);
        progress = Math.Clamp(progress, 0, 1);
        if (progress <= 0.005) return;
        if (progress >= 0.999)
        {
            dc.DrawEllipse(null, style.RingPen, center, radius, radius);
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
        dc.DrawGeometry(null, style.RingPen, geometry);
    }

    /// <summary>The frozen brushes of one palette (made once per theme and accent).</summary>
    private sealed class PillStyle
    {
        public PillStyle(Palette p)
        {
            bool light = p.IsLight;
            Fill = Solid(light ? 0xB3FFFFFFu : 0x12FFFFFFu);
            HoverFill = Solid(light ? 0xF2FFFFFFu : 0x1FFFFFFFu);
            PressedFill = Solid(light ? 0x80FFFFFFu : 0x0BFFFFFFu);
            Border = Frozen(new Pen(Solid(light ? 0x14000000u : 0x17FFFFFFu), 1));

            // The accent (Pulse blue or the Windows accent) running into violet.
            Color from = p.Normal.Color, to = p.Send.Color;
            IconBrush = Gradient(from, to, 1, new Point(0, 0), new Point(1, 1));
            AccentBorder = Frozen(new Pen(Gradient(from, to, 0.75, new Point(0, 0), new Point(1, 0)), 1));
            ProgressFill = Gradient(from, to, light ? 0.22 : 0.30, new Point(0, 0), new Point(1, 0));
            RingTrack = Frozen(new Pen(p.Track, 2.5));
            RingPen = Frozen(new Pen(IconBrush, 2.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
        }

        public Brush Fill { get; }
        public Brush HoverFill { get; }
        public Brush PressedFill { get; }
        public Pen Border { get; }
        public Pen AccentBorder { get; }
        public Brush IconBrush { get; }
        public Brush ProgressFill { get; }
        public Pen RingTrack { get; }
        public Pen RingPen { get; }

        private static SolidColorBrush Solid(uint argb)
        {
            var b = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
            b.Freeze();
            return b;
        }

        private static LinearGradientBrush Gradient(Color from, Color to, double opacity, Point start, Point end)
        {
            byte a = (byte)Math.Round(255 * opacity);
            var b = new LinearGradientBrush(Color.FromArgb(a, from.R, from.G, from.B), Color.FromArgb(a, to.R, to.G, to.B), start, end);
            b.Freeze();
            return b;
        }

        private static Pen Frozen(Pen pen)
        {
            pen.Freeze();
            return pen;
        }
    }
}
