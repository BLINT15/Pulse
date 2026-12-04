using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Pulse.Core.Pomodoro;
using Pulse.Core.Settings;
using Pulse.Taskbar.Hosting;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Taskbar;
using Pulse.Widgets.Theme;

namespace Pulse.Widgets.Pomodoro;

/// <summary>
/// The Pomodoro countdown on the taskbar. The play/pause button starts and stops the timer;
/// anywhere else opens the Pomodoro panel. Redraws once per second while a phase runs, and not
/// at all while the timer stands. Taskbar UI thread; timer changes are posted without blocking.
/// </summary>
public sealed class PomodoroWidget : IWidgetView, IDisposable
{
    public static readonly ModuleRequest Request = new(
        Id: WidgetIds.Pomodoro,
        Priority: 15, // after the audio widget, before system and media
        PreferredZone: ZoneKind.BeforeIcons,
        FullDip: PomodoroLayout.FullWidth,
        CompactDip: PomodoroLayout.CompactWidth,
        IconDip: PomodoroLayout.IconWidth);

    private readonly WidgetContext _context;
    private readonly PomodoroService _pomodoro;
    private readonly Action<WidgetActivation> _onOpen;
    private readonly Action _onToggle;
    private readonly Dispatcher _dispatcher;
    private readonly Border _root;
    private readonly PomodoroStrip _strip;
    private readonly DispatcherTimer _themeTimer;
    private WidgetState? _state;
    private PomodoroState? _pending;
    private int _scheduled;

    private PomodoroWidget(WidgetContext context, PomodoroService pomodoro, Action<WidgetActivation> onOpen, Action onToggle)
    {
        _context = context;
        _pomodoro = pomodoro;
        _onOpen = onOpen;
        _onToggle = onToggle;
        _dispatcher = Dispatcher.CurrentDispatcher;

        _strip = new PomodoroStrip { Palette = Palette.ForTaskbar() };
        _root = new Border { Focusable = false, SnapsToDevicePixels = true, UseLayoutRounding = true, Child = _strip, Background = _strip.Palette.HitTestable };

        _root.MouseMove += (_, e) => SetHover(_strip.CurrentLayout.HitTest(e.GetPosition(_strip)));
        _root.MouseLeave += (_, _) => { _strip.Pressed = PomodoroPart.None; SetHover(PomodoroPart.None); };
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
            _strip.Pressed = PomodoroPart.None;
            _strip.InvalidateVisual();
            if (!same) return;
            if (part == PomodoroPart.Toggle) _onToggle();
            else if (part == PomodoroPart.Open && _state is { } s) _onOpen(new WidgetActivation(_context, s.Rect, s.Edge, s.Scale));
        };

        _themeTimer = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) => CheckTheme(), _dispatcher);
        _themeTimer.Start();

        _pomodoro.Changed += OnChanged;
        Render(_pomodoro.State);
    }

    /// <param name="onToggle">Start or pause (called on the taskbar UI thread; must not block).</param>
    public static ModuleDefinition Definition(PomodoroService pomodoro, Action<WidgetActivation> onOpen, Action onToggle) =>
        new(Request, ctx => new PomodoroWidget(ctx, pomodoro, onOpen, onToggle));

    public FrameworkElement Element => _root;

    public void Apply(WidgetState state)
    {
        _state = state;
        _strip.Level = state.Level;
        TextOptions.SetTextFormattingMode(_root, state.Scale <= 1.01 ? TextFormattingMode.Display : TextFormattingMode.Ideal);
        _strip.InvalidateVisual();
    }

    private void SetHover(PomodoroPart part)
    {
        if (part == _strip.Hovered) return;
        _strip.Hovered = part;
        _strip.InvalidateVisual();
    }

    private void OnChanged(PomodoroState state)
    {
        Volatile.Write(ref _pending, state);
        if (Interlocked.Exchange(ref _scheduled, 1) == 0)
            _dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _scheduled, 0);
                if (Volatile.Read(ref _pending) is { } s) Render(s);
            }, DispatcherPriority.Normal);
    }

    private void Render(PomodoroState state)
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
        _pomodoro.Changed -= OnChanged;
    }
}
