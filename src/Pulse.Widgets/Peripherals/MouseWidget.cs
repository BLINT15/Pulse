using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Pulse.Core.Settings;
using Pulse.Sensors.Peripherals;
using Pulse.Taskbar.Hosting;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Taskbar;
using Pulse.Widgets.Theme;

namespace Pulse.Widgets.Peripherals;

/// <summary>
/// The wireless mouse's battery on the taskbar; a click opens the details. Redraws when the
/// service reports a reading (about once a minute). Taskbar UI thread; changes are posted
/// without blocking.
/// </summary>
public sealed class MouseWidget : IWidgetView, IDisposable
{
    private readonly WidgetContext _context;
    private readonly MouseBatteryService _mouse;
    private readonly Action<WidgetActivation> _onOpen;
    private readonly Dispatcher _dispatcher;
    private readonly Border _root;
    private readonly MouseStrip _strip;
    private readonly DispatcherTimer _themeTimer;
    private WidgetState? _state;
    private MouseBatteryState? _pending;
    private int _scheduled;

    private MouseWidget(WidgetContext context, MouseBatteryService mouse, Action<WidgetActivation> onOpen)
    {
        _context = context;
        _mouse = mouse;
        _onOpen = onOpen;
        _dispatcher = Dispatcher.CurrentDispatcher;

        _strip = new MouseStrip { Palette = Palette.ForTaskbar() };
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

        _mouse.Changed += OnChanged;
        Render(_mouse.State);
    }

    public static ModuleRequest Request { get; } = new(
        Id: WidgetIds.Mouse,
        Priority: 24, // small: it shrinks after the system widget, before the countdown and the media widget
        PreferredZone: ZoneKind.AfterIcons,
        FullDip: MouseLayout.FullWidth,
        CompactDip: MouseLayout.CompactWidth,
        IconDip: MouseLayout.IconWidth);

    public static ModuleDefinition Definition(MouseBatteryService mouse, Action<WidgetActivation> onOpen) =>
        new(Request, ctx => new MouseWidget(ctx, mouse, onOpen));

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

    private void OnChanged(MouseBatteryState state)
    {
        Volatile.Write(ref _pending, state);
        if (Interlocked.Exchange(ref _scheduled, 1) == 0)
            _dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _scheduled, 0);
                if (Volatile.Read(ref _pending) is { } s) Render(s);
            }, DispatcherPriority.Normal);
    }

    private void Render(MouseBatteryState state)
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
        _mouse.Changed -= OnChanged;
    }
}
