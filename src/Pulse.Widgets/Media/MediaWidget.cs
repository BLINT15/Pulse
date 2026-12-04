using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Pulse.Media;
using Pulse.Media.Audio;
using Pulse.Taskbar.Hosting;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Taskbar;
using Pulse.Widgets.Theme;
using Pulse.Core.Settings;

namespace Pulse.Widgets.Media;

/// <summary>Settings of the media widget.</summary>
/// <param name="Visualizer">Show the spectrum bars (moving while something plays, resting while paused).</param>
/// <param name="CoverAccent">Color the bars from the cover art (otherwise the Windows accent color).</param>
/// <param name="Buttons">Previous / play-pause / next on the widget (off: narrower; the panel keeps them).</param>
public sealed record MediaWidgetOptions(bool Visualizer = true, bool CoverAccent = true, bool Buttons = true);

/// <summary>
/// Now playing on the taskbar: cover, title / artist, previous / play-pause / next and the
/// spectrum bars. Lives on the taskbar UI thread; media changes and visualizer frames are
/// posted to it without ever blocking. Invisible and click-through while nothing plays.
/// </summary>
public sealed class MediaWidget : IWidgetView, IDisposable
{
    public static readonly ModuleRequest Request = RequestFor(buttons: true);

    /// <summary>Without the transport buttons the widget asks for less room.</summary>
    public static ModuleRequest RequestFor(bool buttons) => new(
        Id: WidgetIds.Media,
        Priority: 30,
        PreferredZone: ZoneKind.BeforeIcons,
        FullDip: MediaLayout.Width(SizeLevel.Full, buttons),
        CompactDip: MediaLayout.Width(SizeLevel.Compact, buttons),
        IconDip: MediaLayout.IconWidth);

    /// <summary>The resting bars (nothing plays) are dimmer than the moving ones.</summary>
    private const double RestingOpacity = 0.6;

    private static readonly float[] Silence = new float[AudioBars.BarCount];

    private readonly WidgetContext _context;
    private readonly MediaService _media;
    private readonly AudioVisualizer _visualizer;
    private readonly Action<WidgetActivation> _onActivate;
    private readonly MediaWidgetOptions _options;
    private readonly Dispatcher _dispatcher;
    private readonly Border _root;
    private readonly MediaStrip _strip;
    private readonly AudioBars _bars;
    private readonly DispatcherTimer _themeTimer;
    private WidgetState? _state;
    private IDisposable? _frameDemand;
    private MediaSnapshot? _pendingMedia;
    private int _mediaScheduled;
    private float[]? _pendingFrame;
    private int _frameScheduled;
    private Color? _accentFor;
    private bool _resting;

    private MediaWidget(WidgetContext context, MediaService media, AudioVisualizer visualizer, Action<WidgetActivation> onActivate, MediaWidgetOptions options)
    {
        _context = context;
        _media = media;
        _visualizer = visualizer;
        _onActivate = onActivate;
        _options = options;
        _dispatcher = Dispatcher.CurrentDispatcher;

        _strip = new MediaStrip { Palette = Palette.ForTaskbar(), ShowVisualizer = options.Visualizer, ShowButtons = options.Buttons };
        _bars = new AudioBars
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Hidden,
            IsHitTestVisible = false,
        };
        var grid = new Grid();
        grid.Children.Add(_strip);
        grid.Children.Add(_bars);
        _root = new Border
        {
            Focusable = false,
            SnapsToDevicePixels = true,
            UseLayoutRounding = true,
            Child = grid,
        };
        _strip.SizeChanged += (_, _) => PositionBars();

        _root.MouseMove += (_, e) => SetHover(_strip.CurrentLayout.HitTest(e.GetPosition(_strip)));
        _root.MouseLeave += (_, _) => { _strip.Pressed = MediaPart.None; SetHover(MediaPart.None); };
        _root.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            _strip.Pressed = _strip.CurrentLayout.HitTest(e.GetPosition(_strip));
            _strip.InvalidateVisual();
        };
        _root.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            var part = _strip.CurrentLayout.HitTest(e.GetPosition(_strip));
            bool same = part == _strip.Pressed;
            _strip.Pressed = MediaPart.None;
            _strip.InvalidateVisual();
            if (same) Activate(part);
        };

        _themeTimer = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) => CheckTheme(), _dispatcher);
        _themeTimer.Start();

        _media.Changed += OnMediaChanged;
        _visualizer.FrameReady += OnFrame;
        Render(_media.Current);
    }

    public static ModuleDefinition Definition(MediaService media, AudioVisualizer visualizer, Action<WidgetActivation> onActivate,
        MediaWidgetOptions? options = null)
    {
        options ??= new();
        return new(RequestFor(options.Buttons), ctx => new MediaWidget(ctx, media, visualizer, onActivate, options));
    }

    public FrameworkElement Element => _root;

    public void Apply(WidgetState state)
    {
        _state = state;
        _strip.Level = state.Level;
        TextOptions.SetTextFormattingMode(_root, state.Scale <= 1.01 ? TextFormattingMode.Display : TextFormattingMode.Ideal);
        _strip.InvalidateVisual();
        PositionBars();
        UpdateFrameDemand();
    }

    // ---- input --------------------------------------------------------------------------

    private void SetHover(MediaPart part)
    {
        if (_strip.Media is null) part = MediaPart.None;
        if (part == _strip.Hovered) return;
        _strip.Hovered = part;
        _strip.InvalidateVisual();
    }

    private void Activate(MediaPart part)
    {
        var m = _strip.Media;
        if (m is null) return;
        switch (part)
        {
            case MediaPart.Previous when m.CanPrevious: _media.Previous(); break;
            case MediaPart.PlayPause when m.CanPlayPause: _media.TogglePlayPause(); break;
            case MediaPart.Next when m.CanNext: _media.Next(); break;
            case MediaPart.Open when _state is { } s: _onActivate(new WidgetActivation(_context, s.Rect, s.Edge, s.Scale)); break;
        }
    }

    // ---- data (posted from other threads, coalesced) -------------------------------------

    private void OnMediaChanged(MediaSnapshot? snapshot)
    {
        Volatile.Write(ref _pendingMedia, snapshot);
        if (Interlocked.Exchange(ref _mediaScheduled, 1) == 0)
            _dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _mediaScheduled, 0);
                Render(Volatile.Read(ref _pendingMedia));
            }, DispatcherPriority.Normal);
    }

    private void OnFrame(float[] levels)
    {
        Volatile.Write(ref _pendingFrame, levels);
        if (Interlocked.Exchange(ref _frameScheduled, 1) == 0)
            _dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _frameScheduled, 0);
                // A frame that was on its way when the music paused must not lift the resting bars.
                if (_frameDemand is not null && Volatile.Read(ref _pendingFrame) is { } f) _bars.SetLevels(f);
            }, DispatcherPriority.Render);
    }

    private void Render(MediaSnapshot? m)
    {
        _strip.Media = m;
        // Hit-testable only while there is something to show; otherwise clicks reach the taskbar.
        _root.Background = m is null ? null : _strip.Palette.HitTestable;
        if (m is null) _strip.Hovered = MediaPart.None;
        UpdateAccent(m);
        _strip.InvalidateVisual();
        PositionBars();
        UpdateFrameDemand();
    }

    private void UpdateAccent(MediaSnapshot? m)
    {
        var accent = _options.CoverAccent ? m?.Accent : SystemAccent.Color();
        if (accent == _accentFor && _bars.Fill is not null && accent is not null) return;
        _accentFor = accent;
        if (accent is { } c)
        {
            var brush = new SolidColorBrush(Pulse.Media.Accent.ForBackground(c, darkBackground: !_strip.Palette.IsLight));
            brush.Freeze();
            _bars.Fill = brush;
        }
        else
        {
            _bars.Fill = _strip.Palette.Normal;
        }
        _bars.InvalidateVisual();
    }

    private void PositionBars()
    {
        // Full and compact, playing or paused (empty only at icon size or with the visualizer off).
        var viz = _strip.Media is null ? Rect.Empty : _strip.CurrentLayout.Visualizer;
        _bars.Visibility = viz.IsEmpty ? Visibility.Hidden : Visibility.Visible;
        if (viz.IsEmpty) return;
        int count = _strip.Level == SizeLevel.Full ? AudioBars.BarCount : AudioBars.CompactBarCount;
        if (_bars.Count != count)
        {
            _bars.Count = count;
            _bars.InvalidateVisual();
        }
        _bars.Margin = new Thickness(viz.Left, viz.Top, 0, 0);
        _bars.Width = viz.Width;
        _bars.Height = viz.Height;
    }

    /// <summary>
    /// Visualizer frames are only needed while something plays and the bars can be seen; the rest
    /// of the time the bars rest (dimmer, as dots) and the visualizer is not asked for frames.
    /// </summary>
    private void UpdateFrameDemand()
    {
        bool want = _options.Visualizer && _state?.Level is SizeLevel.Full or SizeLevel.Compact && _strip.Media?.IsPlaying == true;
        if (want && _frameDemand is null)
        {
            _frameDemand = _visualizer.RequestFrames();
            _bars.Opacity = 1;
            _resting = false;
        }
        else if (!want && _frameDemand is not null)
        {
            _frameDemand.Dispose();
            _frameDemand = null;
        }
        if (!want && !_resting)
        {
            _bars.SetLevels(Silence);
            _bars.Opacity = RestingOpacity;
            _resting = true;
        }
    }

    private void CheckTheme()
    {
        var palette = Palette.ForTaskbar();
        if (ReferenceEquals(palette, _strip.Palette)) return;
        _strip.Palette = palette;
        _accentFor = null;
        Render(_strip.Media);
    }

    public void Dispose()
    {
        _themeTimer.Stop();
        _media.Changed -= OnMediaChanged;
        _visualizer.FrameReady -= OnFrame;
        _frameDemand?.Dispose();
        _frameDemand = null;
    }
}
