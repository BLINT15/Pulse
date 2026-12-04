using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Pulse.Core.Dates;
using Pulse.Core.Settings;
using Pulse.Taskbar.Hosting;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Taskbar;
using Pulse.Widgets.Theme;

namespace Pulse.Widgets.Dates;

/// <summary>
/// The date countdown on the taskbar: one date, the nearest or the chosen one; a click opens the
/// list. Redraws when its text changes (every second, minute or day, by the format). Taskbar UI
/// thread; changes are posted without blocking.
/// </summary>
public sealed class CountdownWidget : IWidgetView, IDisposable
{
    private readonly WidgetContext _context;
    private readonly CountdownService _countdown;
    private readonly Action<WidgetActivation> _onOpen;
    private readonly Dispatcher _dispatcher;
    private readonly Border _root;
    private readonly CountdownStrip _strip;
    private readonly DispatcherTimer _themeTimer;
    private WidgetState? _state;
    private CountdownSnapshot? _pending;
    private int _scheduled;

    private CountdownWidget(WidgetContext context, CountdownService countdown, Action<WidgetActivation> onOpen)
    {
        _context = context;
        _countdown = countdown;
        _onOpen = onOpen;
        _dispatcher = Dispatcher.CurrentDispatcher;

        _strip = new CountdownStrip { Palette = Palette.ForTaskbar() };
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

        _countdown.Changed += OnChanged;
        Render(_countdown.State);
    }

    /// <summary>The widths follow the format (a rebuild after a change of format picks them up).</summary>
    public static ModuleRequest RequestFor(CountdownFormat format) => new(
        Id: WidgetIds.Countdown,
        Priority: 28, // always in view: it shrinks only before the media widget
        PreferredZone: ZoneKind.BeforeIcons,
        FullDip: CountdownLayout.FullWidth(format),
        CompactDip: CountdownLayout.CompactWidth(format),
        IconDip: CountdownLayout.IconWidth);

    public static ModuleDefinition Definition(CountdownService countdown, CountdownFormat format, Action<WidgetActivation> onOpen) =>
        new(RequestFor(format), ctx => new CountdownWidget(ctx, countdown, onOpen));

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

    private void OnChanged(CountdownSnapshot state)
    {
        Volatile.Write(ref _pending, state);
        if (Interlocked.Exchange(ref _scheduled, 1) == 0)
            _dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _scheduled, 0);
                if (Volatile.Read(ref _pending) is { } s) Render(s);
            }, DispatcherPriority.Normal);
    }

    private void Render(CountdownSnapshot state)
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
        _countdown.Changed -= OnChanged;
    }
}
