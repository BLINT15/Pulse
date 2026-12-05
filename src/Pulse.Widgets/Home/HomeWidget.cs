using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Pulse.Core.Home;
using Pulse.Core.Settings;
using Pulse.Taskbar.Hosting;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Taskbar;
using Pulse.Widgets.Theme;

namespace Pulse.Widgets.Home;

/// <summary>
/// The home widget on the taskbar: how many of the panel's devices are on; a click opens the
/// panel. Redraws when Home Assistant reports a change. Taskbar UI thread; changes are posted
/// without blocking.
/// </summary>
public sealed class HomeWidget : IWidgetView, IDisposable
{
    private readonly WidgetContext _context;
    private readonly HomeService _home;
    private readonly Action<WidgetActivation> _onOpen;
    private readonly Dispatcher _dispatcher;
    private readonly Border _root;
    private readonly HomeStrip _strip;
    private readonly DispatcherTimer _themeTimer;
    private WidgetState? _state;
    private HomeSnapshot? _pending;
    private int _scheduled;

    private HomeWidget(WidgetContext context, HomeService home, Action<WidgetActivation> onOpen)
    {
        _context = context;
        _home = home;
        _onOpen = onOpen;
        _dispatcher = Dispatcher.CurrentDispatcher;

        _strip = new HomeStrip { Palette = Palette.ForTaskbar() };
        _root = new Border { Focusable = false, SnapsToDevicePixels = true, UseLayoutRounding = true, Child = _strip, Background = _strip.Palette.HitTestable };

        _root.MouseEnter += (_, _) => SetHover(true);
        _root.MouseLeave += (_, _) =>
        {
            _strip.Pressed = false;
            SetHover(false);
        };
        _root.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            _strip.Pressed = true;
            _strip.InvalidateVisual();
        };
        _root.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            bool pressed = _strip.Pressed;
            _strip.Pressed = false;
            _strip.InvalidateVisual();
            if (pressed && _state is { } s) _onOpen(new WidgetActivation(_context, s.Rect, s.Edge, s.Scale));
        };

        _themeTimer = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) => CheckTheme(), _dispatcher);
        _themeTimer.Start();

        _home.Changed += OnChanged;
        Render(_home.Snapshot);
    }

    public static ModuleRequest Request { get; } = new(
        Id: WidgetIds.Home,
        Priority: 19, // the label goes after the timers', before the system widget shrinks
        PreferredZone: ZoneKind.AfterIcons,
        FullDip: HomeLayout.FullWidth,
        CompactDip: HomeLayout.CompactWidth,
        IconDip: HomeLayout.IconWidth);

    public static ModuleDefinition Definition(HomeService home, Action<WidgetActivation> onOpen) =>
        new(Request, ctx => new HomeWidget(ctx, home, onOpen));

    public FrameworkElement Element => _root;

    public void Apply(WidgetState state)
    {
        _state = state;
        _strip.Level = state.Level;
        TextOptions.SetTextFormattingMode(_root, state.Scale <= 1.01 ? TextFormattingMode.Display : TextFormattingMode.Ideal);
        _strip.InvalidateVisual();
    }

    private void SetHover(bool on)
    {
        if (on == _strip.Hovered) return;
        _strip.Hovered = on;
        _strip.InvalidateVisual();
    }

    private void OnChanged(HomeSnapshot state)
    {
        Volatile.Write(ref _pending, state);
        if (Interlocked.Exchange(ref _scheduled, 1) == 0)
            _dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _scheduled, 0);
                if (Volatile.Read(ref _pending) is { } s) Render(s);
            }, DispatcherPriority.Normal);
    }

    private void Render(HomeSnapshot state)
    {
        // Attribute changes (a light's brightness, a sensor's reading) change nothing here.
        string before = Key(_strip.State), after = Key(state);
        _strip.State = state;
        if (before != after) _strip.InvalidateVisual();
    }

    private static string Key(HomeSnapshot s) => $"{s.Connection}|{s.OnCount}|{s.SwitchableCount}|{HomeWidgetText.Summary(s)}";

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
        _home.Changed -= OnChanged;
    }
}
