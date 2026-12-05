using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Pulse.Sensors.Peripherals;
using Pulse.Taskbar.Hosting;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Taskbar;
using Pulse.Widgets.Theme;

namespace Pulse.Widgets.Peripherals;

/// <summary>
/// A wireless device's battery on the taskbar (mouse, headset); a click opens the details.
/// Redraws when the device reports a reading (about once a minute). Taskbar UI thread; changes
/// are posted without blocking.
/// </summary>
public sealed class BatteryWidget : IWidgetView, IDisposable
{
    private readonly WidgetContext _context;
    private readonly IBatteryDevice _device;
    private readonly Action<WidgetActivation> _onOpen;
    private readonly Dispatcher _dispatcher;
    private readonly Border _root;
    private readonly BatteryStrip _strip;
    private readonly DispatcherTimer _themeTimer;
    private WidgetState? _state;
    private BatteryState? _pending;
    private int _scheduled;

    private BatteryWidget(WidgetContext context, IBatteryDevice device, BatteryLook look, Action<WidgetActivation> onOpen)
    {
        _context = context;
        _device = device;
        _onOpen = onOpen;
        _dispatcher = Dispatcher.CurrentDispatcher;

        _strip = new BatteryStrip { Look = look, Palette = Palette.ForTaskbar() };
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

        _device.Changed += OnChanged;
        Render(_device.State);
    }

    public static ModuleRequest RequestFor(BatteryLook look) => new(
        Id: look.Id,
        Priority: look.Priority,
        PreferredZone: ZoneKind.AfterIcons,
        FullDip: BatteryLayout.FullWidth,
        CompactDip: BatteryLayout.CompactWidth,
        IconDip: BatteryLayout.IconWidth);

    public static ModuleDefinition Definition(IBatteryDevice device, BatteryLook look, Action<WidgetActivation> onOpen) =>
        new(RequestFor(look), ctx => new BatteryWidget(ctx, device, look, onOpen));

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

    private void OnChanged(BatteryState state)
    {
        Volatile.Write(ref _pending, state);
        if (Interlocked.Exchange(ref _scheduled, 1) == 0)
            _dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _scheduled, 0);
                if (Volatile.Read(ref _pending) is { } s) Render(s);
            }, DispatcherPriority.Normal);
    }

    private void Render(BatteryState state)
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
        _device.Changed -= OnChanged;
    }
}
