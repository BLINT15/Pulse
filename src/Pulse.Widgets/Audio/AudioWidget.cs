using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Pulse.Media.Audio;
using Pulse.Taskbar.Hosting;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Taskbar;
using Pulse.Widgets.Theme;
using Pulse.Core.Settings;

namespace Pulse.Widgets.Audio;

/// <summary>
/// The current output (icon, name, volume) and the microphone on the taskbar. Clicking the
/// microphone mutes or unmutes it; clicking anywhere else opens the audio panel. Lives on the
/// taskbar UI thread; audio state is posted to it without blocking.
/// </summary>
public sealed class AudioWidget : IWidgetView, IDisposable
{
    public static readonly ModuleRequest Request = new(
        Id: WidgetIds.Audio,
        Priority: 10, // shrinks before the system and media widgets
        PreferredZone: ZoneKind.AfterIcons,
        FullDip: AudioLayout.FullWidth,
        CompactDip: AudioLayout.CompactWidth,
        IconDip: AudioLayout.IconWidth);

    private readonly WidgetContext _context;
    private readonly AudioDevices _audio;
    private readonly Action<WidgetActivation> _onOpen;
    private readonly Action _onToggleMicrophone;
    private readonly Dispatcher _dispatcher;
    private readonly Border _root;
    private readonly AudioStrip _strip;
    private readonly DispatcherTimer _themeTimer;
    private WidgetState? _state;
    private AudioState? _pending;
    private int _scheduled;

    private AudioWidget(WidgetContext context, AudioDevices audio, Action<WidgetActivation> onOpen, Action onToggleMicrophone)
    {
        _context = context;
        _audio = audio;
        _onOpen = onOpen;
        _onToggleMicrophone = onToggleMicrophone;
        _dispatcher = Dispatcher.CurrentDispatcher;

        _strip = new AudioStrip { Palette = Palette.ForTaskbar() };
        _root = new Border { Focusable = false, SnapsToDevicePixels = true, UseLayoutRounding = true, Child = _strip };

        _root.MouseMove += (_, e) => SetHover(_strip.CurrentLayout.HitTest(e.GetPosition(_strip)));
        _root.MouseLeave += (_, _) => { _strip.Pressed = AudioPart.None; SetHover(AudioPart.None); };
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
            _strip.Pressed = AudioPart.None;
            _strip.InvalidateVisual();
            if (same) Activate(part);
        };
        // Scrolling over the widget changes the volume, as on the Windows volume icon.
        _root.MouseWheel += (_, e) =>
        {
            e.Handled = true;
            if (_strip.State.Output is { } output)
                _audio.SetVolume(output.Id, (float)(Math.Round(output.Volume * 50 + Math.Sign(e.Delta)) / 50));
        };

        _themeTimer = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) => CheckTheme(), _dispatcher);
        _themeTimer.Start();

        _audio.Changed += OnAudioChanged;
        Render(_audio.Current);
    }

    public static ModuleDefinition Definition(AudioDevices audio, Action<WidgetActivation> onOpen, Action onToggleMicrophone) =>
        new(Request, ctx => new AudioWidget(ctx, audio, onOpen, onToggleMicrophone));

    public FrameworkElement Element => _root;

    public void Apply(WidgetState state)
    {
        _state = state;
        _strip.Level = state.Level;
        TextOptions.SetTextFormattingMode(_root, state.Scale <= 1.01 ? TextFormattingMode.Display : TextFormattingMode.Ideal);
        _strip.InvalidateVisual();
    }

    private void SetHover(AudioPart part)
    {
        if (_strip.State.Output is null) part = AudioPart.None;
        if (part == _strip.Hovered) return;
        _strip.Hovered = part;
        _strip.InvalidateVisual();
    }

    private void Activate(AudioPart part)
    {
        if (_strip.State.Output is null) return;
        switch (part)
        {
            case AudioPart.Microphone: _onToggleMicrophone(); break;
            case AudioPart.Open when _state is { } s: _onOpen(new WidgetActivation(_context, s.Rect, s.Edge, s.Scale)); break;
        }
    }

    private void OnAudioChanged(AudioState state)
    {
        Volatile.Write(ref _pending, state);
        if (Interlocked.Exchange(ref _scheduled, 1) == 0)
            _dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _scheduled, 0);
                if (Volatile.Read(ref _pending) is { } s) Render(s);
            }, DispatcherPriority.Normal);
    }

    private void Render(AudioState state)
    {
        _strip.State = state;
        // Hit-testable only with something to show; otherwise clicks reach the taskbar.
        _root.Background = state.Output is null ? null : _strip.Palette.HitTestable;
        if (state.Output is null) _strip.Hovered = AudioPart.None;
        _strip.InvalidateVisual();
    }

    private void CheckTheme()
    {
        var palette = Palette.ForTaskbar();
        if (ReferenceEquals(palette, _strip.Palette)) return;
        _strip.Palette = palette;
        Render(_strip.State);
    }

    public void Dispose()
    {
        _themeTimer.Stop();
        _audio.Changed -= OnAudioChanged;
    }
}
