using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Pulse.Core;
using Pulse.Taskbar.Hosting;
using Pulse.Taskbar.Layout;

namespace Pulse.App.Widgets;

/// <summary>
/// F0 test widget: shows which taskbar it is on, its DPI and size level, a seconds clock
/// (proves the taskbar UI thread is alive) and a click counter (proves input reaches us).
/// Runs on the taskbar UI thread.
/// </summary>
internal sealed class SpikeWidget : IWidgetView
{
    public static readonly ModuleRequest Request = new(
        Id: "spike",
        Priority: 10,
        PreferredZone: ZoneKind.AfterIcons,
        FullDip: 230,
        CompactDip: 120,
        IconDip: 40);

    public static ModuleDefinition Definition { get; } = new(Request, ctx => new SpikeWidget(ctx));

    private static readonly Brush NormalBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xD0, 0x1F, 0x6F, 0xC9)));
    private static readonly Brush HoverBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xF0, 0x2B, 0x88, 0xF0)));

    private readonly WidgetContext _context;
    private readonly Border _root;
    private readonly TextBlock _title;
    private readonly TextBlock _clock;
    private readonly DispatcherTimer _timer;
    private WidgetState? _state;
    private int _clicks;

    private SpikeWidget(WidgetContext context)
    {
        _context = context;

        _title = new TextBlock
        {
            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _clock = new TextBlock
        {
            Foreground = Brushes.White,
            Opacity = 0.85,
            FontSize = 12,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _title, _clock },
        };

        _root = new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = NormalBrush,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 0, 8, 0),
            Focusable = false,
            Cursor = Cursors.Hand,
            Child = panel,
        };
        _root.MouseEnter += (_, _) => _root.Background = HoverBrush;
        _root.MouseLeave += (_, _) => _root.Background = NormalBrush;
        _root.MouseLeftButtonUp += (_, e) =>
        {
            _clicks++;
            Render();
            Log.Info($"Spike widget on taskbar #{_context.TaskbarIndex} ({_context.MonitorName}) clicked ({_clicks})");
            e.Handled = true;
        };

        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (_, _) => Render(), _root.Dispatcher);
        _timer.Start();
        Render();
    }

    public FrameworkElement Element => _root;

    public void Apply(WidgetState state)
    {
        _state = state;
        Render();
    }

    private void Render()
    {
        var level = _state?.Level ?? SizeLevel.Full;
        int percent = (int)Math.Round((_state?.Scale ?? 1) * 100);
        string monitor = $"M{_context.TaskbarIndex + 1}";

        _title.Text = level switch
        {
            SizeLevel.Full => $"Pulse · {monitor} · {percent}%{(_clicks > 0 ? $" · {_clicks}×" : "")}",
            SizeLevel.Compact => $"Pulse {monitor}",
            _ => "P",
        };
        _clock.Text = level == SizeLevel.Icon ? string.Empty : DateTime.Now.ToString("HH:mm:ss");
    }

    private static Brush Freeze(Brush b)
    {
        b.Freeze();
        return b;
    }
}
