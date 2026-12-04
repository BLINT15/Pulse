using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Pulse.Core.Settings;
using Pulse.Core.Timers;
using Pulse.Taskbar.Hosting;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Taskbar;
using Pulse.Widgets.Theme;

namespace Pulse.Widgets.Timers;

/// <summary>
/// The stopwatch or the timer on the taskbar. The play/pause button starts and stops the clock
/// shown; anywhere else opens the panel. Redraws once per second while a clock runs, and not at
/// all while both stand. Taskbar UI thread; changes are posted without blocking.
/// </summary>
public sealed class TimerWidget : IWidgetView, IDisposable
{
    public static readonly ModuleRequest Request = new(
        Id: WidgetIds.Timer,
        Priority: 12, // after the audio widget, before the Pomodoro
        PreferredZone: ZoneKind.BeforeIcons,
        FullDip: TimerLayout.FullWidth,
        CompactDip: TimerLayout.CompactWidth,
        IconDip: TimerLayout.IconWidth);

    private readonly WidgetContext _context;
    private readonly TimerService _timers;
    private readonly Action<WidgetActivation> _onOpen;
    private readonly Action _onToggle;
    private readonly Dispatcher _dispatcher;
    private readonly Border _root;
    private readonly TimerStrip _strip;
    private readonly DispatcherTimer _themeTimer;
    private WidgetState? _state;
    private TimerSnapshot? _pending;
    private int _scheduled;

    private TimerWidget(WidgetContext context, TimerService timers, Action<WidgetActivation> onOpen, Action onToggle)
    {
        _context = context;
        _timers = timers;
        _onOpen = onOpen;
        _onToggle = onToggle;
        _dispatcher = Dispatcher.CurrentDispatcher;

        _strip = new TimerStrip { Palette = Palette.ForTaskbar() };
        _root = new Border { Focusable = false, SnapsToDevicePixels = true, UseLayoutRounding = true, Child = _strip, Background = _strip.Palette.HitTestable };

        _root.MouseMove += (_, e) => SetHover(_strip.CurrentLayout.HitTest(e.GetPosition(_strip)));
        _root.MouseLeave += (_, _) => { _strip.Pressed = TimerPart.None; SetHover(TimerPart.None); };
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
            _strip.Pressed = TimerPart.None;
            _strip.InvalidateVisual();
            if (!same) return;
            if (part == TimerPart.Toggle) _onToggle();
            else if (part == TimerPart.Open && _state is { } s) _onOpen(new WidgetActivation(_context, s.Rect, s.Edge, s.Scale));
        };

        _themeTimer = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) => CheckTheme(), _dispatcher);
        _themeTimer.Start();

        _timers.Changed += OnChanged;
        Render(_timers.State);
    }

    /// <param name="onToggle">Start or pause the shown clock (called on the taskbar UI thread; must not block).</param>
    public static ModuleDefinition Definition(TimerService timers, Action<WidgetActivation> onOpen, Action onToggle) =>
        new(Request, ctx => new TimerWidget(ctx, timers, onOpen, onToggle));

    public FrameworkElement Element => _root;

    public void Apply(WidgetState state)
    {
        _state = state;
        _strip.Level = state.Level;
        TextOptions.SetTextFormattingMode(_root, state.Scale <= 1.01 ? TextFormattingMode.Display : TextFormattingMode.Ideal);
        _strip.InvalidateVisual();
    }

    private void SetHover(TimerPart part)
    {
        if (part == _strip.Hovered) return;
        _strip.Hovered = part;
        _strip.InvalidateVisual();
    }

    private void OnChanged(TimerSnapshot state)
    {
        Volatile.Write(ref _pending, state);
        if (Interlocked.Exchange(ref _scheduled, 1) == 0)
            _dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _scheduled, 0);
                if (Volatile.Read(ref _pending) is { } s) Render(s);
            }, DispatcherPriority.Normal);
    }

    private void Render(TimerSnapshot state)
    {
        _strip.State = state;
        _strip.InvalidateVisual();
    }

    private void CheckTheme()
    {
        var palette = Palette.ForTaskbar();
        if (ReferenceEquals(palette, _strip.Palette)) return;
        _strip.Palette = palette;
        _root.Background = palette.HitTestable;
        _strip.InvalidateVisual();
    }

    public void Dispose()
    {
        _themeTimer.Stop();
        _timers.Changed -= OnChanged;
    }
}
