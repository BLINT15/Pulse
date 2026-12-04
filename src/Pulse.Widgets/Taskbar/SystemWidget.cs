using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Pulse.Sensors;
using Pulse.Sensors.Fps;
using Pulse.Sensors.Model;
using Pulse.Taskbar.Hosting;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Theme;
using Pulse.Core.Settings;

namespace Pulse.Widgets.Taskbar;

/// <summary>A click on a taskbar widget: where it is, so a flyout can open next to it.</summary>
public sealed record WidgetActivation(WidgetContext Context, RectPx Rect, TaskbarEdge Edge, double Scale);

/// <summary>
/// CPU / GPU / RAM / network meters on the taskbar. Lives on the taskbar UI thread: receives
/// snapshots from the sensor thread through a coalescing, non-blocking post.
/// </summary>
public sealed class SystemWidget : IWidgetView, IDisposable
{
    public static readonly ModuleRequest Request = new(
        Id: WidgetIds.System,
        Priority: 20,
        PreferredZone: ZoneKind.AfterIcons,
        FullDip: SystemStrip.FullWidth,
        CompactDip: SystemStrip.CompactWidth,
        IconDip: SystemStrip.IconWidth);

    private static readonly TimeSpan ThemeCheckInterval = TimeSpan.FromSeconds(5);

    private readonly WidgetContext _context;
    private readonly SensorService _sensors;
    private readonly FrameRateMonitor? _frames;
    private readonly Action<WidgetActivation> _onActivate;
    private readonly Border _root;
    private readonly SystemStrip _strip;
    private readonly Dispatcher _dispatcher;
    private SensorSnapshot? _pending;
    private int _renderScheduled;
    private FrameRateReading? _pendingFrames;
    private int _framesScheduled;
    private WidgetState? _state;
    private long _themeCheckedAt;
    private bool _hovered;
    private bool _pressed;

    private SystemWidget(WidgetContext context, SensorService sensors, FrameRateMonitor? frames, Action<WidgetActivation> onActivate)
    {
        _context = context;
        _sensors = sensors;
        _frames = frames;
        _onActivate = onActivate;
        _dispatcher = Dispatcher.CurrentDispatcher;

        _strip = new SystemStrip { Palette = Palette.ForTaskbar() };
        _root = new Border
        {
            CornerRadius = new CornerRadius(4),
            Background = _strip.Palette.HitTestable,
            Focusable = false,
            SnapsToDevicePixels = true,
            UseLayoutRounding = true,
            Child = _strip,
        };
        _themeCheckedAt = Stopwatch.GetTimestamp();

        _root.MouseEnter += (_, _) => { _hovered = true; UpdateBackground(); };
        _root.MouseLeave += (_, _) => { _hovered = false; _pressed = false; UpdateBackground(); };
        _root.MouseLeftButtonDown += (_, e) =>
        {
            _pressed = true;
            UpdateBackground();
            e.Handled = true;
        };
        _root.MouseLeftButtonUp += (_, e) =>
        {
            _pressed = false;
            UpdateBackground();
            e.Handled = true;
            if (_state is { } s) _onActivate(new WidgetActivation(_context, s.Rect, s.Edge, s.Scale));
        };

        _sensors.SnapshotReady += OnSnapshot;
        if (_sensors.Latest is { } latest) Render(latest);
        if (_frames is not null)
        {
            _frames.Updated += OnFrames;
            _strip.Frames = _frames.Latest;
        }
    }

    public static ModuleDefinition Definition(SensorService sensors, FrameRateMonitor? frames, Action<WidgetActivation> onActivate) =>
        new(Request, ctx => new SystemWidget(ctx, sensors, frames, onActivate));

    public FrameworkElement Element => _root;

    public void Apply(WidgetState state)
    {
        _state = state;
        _strip.Level = state.Level;
        UpdateBackground(); // the shared button shape only applies at icon size
        // Display mode keeps 10-14 px text crisp at 100%; at higher scales ideal mode looks better.
        TextOptions.SetTextFormattingMode(_root, state.Scale <= 1.01 ? TextFormattingMode.Display : TextFormattingMode.Ideal);
        _strip.InvalidateVisual();
    }

    // Sensor thread. Never blocks: at most one render is queued at a time.
    private void OnSnapshot(SensorSnapshot snapshot)
    {
        Volatile.Write(ref _pending, snapshot);
        if (Interlocked.Exchange(ref _renderScheduled, 1) == 0)
            _dispatcher.BeginInvoke(RenderPending, DispatcherPriority.Normal);
    }

    // Frame rate timer thread: same coalescing, non-blocking post as the snapshots.
    private void OnFrames(FrameRateReading? reading)
    {
        Volatile.Write(ref _pendingFrames, reading);
        if (Interlocked.Exchange(ref _framesScheduled, 1) == 0)
            _dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _framesScheduled, 0);
                _strip.Frames = Volatile.Read(ref _pendingFrames);
                _strip.InvalidateVisual();
            }, DispatcherPriority.Normal);
    }

    private void RenderPending()
    {
        Interlocked.Exchange(ref _renderScheduled, 0);
        if (Volatile.Read(ref _pending) is { } snapshot) Render(snapshot);
    }

    private void Render(SensorSnapshot s)
    {
        if (Stopwatch.GetElapsedTime(_themeCheckedAt) > ThemeCheckInterval)
        {
            _themeCheckedAt = Stopwatch.GetTimestamp();
            var palette = Palette.ForTaskbar();
            if (!ReferenceEquals(palette, _strip.Palette))
            {
                _strip.Palette = palette;
                UpdateBackground();
            }
        }

        _strip.Cpu = s.Cpu?.TotalPercent;
        _strip.Gpu = s.Gpu?.UtilizationPercent;
        _strip.Ram = s.Memory?.UsedPercent;
        _strip.Down = s.Network?.ReceiveBytesPerSec;
        _strip.Up = s.Network?.SendBytesPerSec;
        _strip.InvalidateVisual();
    }

    /// <summary>
    /// Hover and press: the widget's own highlight, or at icon size the shared button shape
    /// (settings: Gombstílus).
    /// </summary>
    private void UpdateBackground()
    {
        var palette = _strip.Palette;
        bool chrome = !IconChrome.Own && _strip.Level == SizeLevel.Icon;
        _root.Background = chrome ? palette.HitTestable : _pressed ? palette.Pressed : _hovered ? palette.Hover : palette.HitTestable;
        bool hovered = chrome && _hovered, pressed = chrome && _pressed;
        if (_strip.Hovered == hovered && _strip.Pressed == pressed) return;
        _strip.Hovered = hovered;
        _strip.Pressed = pressed;
        _strip.InvalidateVisual();
    }

    public void Dispose()
    {
        _sensors.SnapshotReady -= OnSnapshot;
        if (_frames is not null) _frames.Updated -= OnFrames;
    }
}
