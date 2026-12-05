using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Pulse.Sensors.Peripherals;
using Pulse.Widgets.Peripherals;

namespace Pulse.Widgets.Flyouts;

/// <summary>
/// A wireless device's battery panel (mouse, headset): the device's name, the percentage large
/// with a bar, charging (if the device tells), and when it was read; a button reads it again.
/// </summary>
public sealed class BatteryFlyout : FlyoutWindow
{
    public const double FlyoutWidth = 300;

    private readonly IBatteryDevice _device;
    private readonly BatteryLook _look;
    private readonly TextBlock _name, _big, _status, _note;
    private readonly ColumnDefinition _filled, _empty;
    private readonly Border _fill;
    private readonly Border _main;
    private readonly Border _none;
    private BatteryState? _pending;
    private int _scheduled;

    public BatteryFlyout(IBatteryDevice device, BatteryLook look)
        : base(look.LogName, $"Pulse – {look.FallbackName}", FlyoutWidth)
    {
        _device = device;
        _look = look;

        var title = Text(look.Title, 12, FontWeights.Normal, Palette.Secondary);
        title.Margin = new Thickness(2, 0, 2, 10);

        _name = Text("", 13, FontWeights.SemiBold, Palette.Normal);
        _name.TextTrimming = TextTrimming.CharacterEllipsis;
        _big = Text("", 32, FontWeights.SemiBold, Palette.Foreground, DisplayFont);
        _big.Margin = new Thickness(0, -2, 0, 4);

        _filled = new ColumnDefinition();
        _empty = new ColumnDefinition();
        _fill = new Border { CornerRadius = new CornerRadius(2), Background = Palette.Normal };
        var bar = new Grid { Height = 4, Margin = new Thickness(0, 0, 0, 10) };
        bar.ColumnDefinitions.Add(_filled);
        bar.ColumnDefinitions.Add(_empty);
        var track = new Border { CornerRadius = new CornerRadius(2), Background = Palette.Track };
        Grid.SetColumnSpan(track, 2);
        bar.Children.Add(track);
        bar.Children.Add(_fill);

        _status = Note("");
        _note = Note("");
        _note.Margin = new Thickness(0, 6, 0, 0);
        _main = Card(_name, _big, bar, _status, _note);
        _none = Card(Note(look.NoneText));

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 6) };
        footer.Children.Add(FlyoutButton("Frissítés most", _device.Refresh));

        var stack = new StackPanel();
        stack.Children.Add(title);
        stack.Children.Add(_none);
        stack.Children.Add(_main);
        stack.Children.Add(footer);
        Content = new Border { Padding = new Thickness(14, 12, 14, 6), Child = stack };
    }

    protected override void BeforeShow() => Render(_device.State);

    protected override void StartUpdates()
    {
        _device.Changed += OnChanged;
        Render(_device.State);
    }

    protected override void StopUpdates() => _device.Changed -= OnChanged;

    private void OnChanged(BatteryState state)
    {
        Volatile.Write(ref _pending, state);
        if (Interlocked.Exchange(ref _scheduled, 1) == 0)
            Dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _scheduled, 0);
                if (Volatile.Read(ref _pending) is { } s) Render(s);
            }, DispatcherPriority.Normal);
    }

    private void Render(BatteryState s)
    {
        bool known = s.Battery is not null;
        _none.Visibility = known ? Visibility.Collapsed : Visibility.Visible;
        _main.Visibility = known ? Visibility.Visible : Visibility.Collapsed;
        if (s.Battery is not { } b) return;

        var accent = BatteryText.LevelBrush(s.Level, Palette, Palette.Normal);
        _name.Text = BatteryText.Name(s, _look);
        _big.Text = BatteryText.Percent(s);
        _big.Foreground = BatteryText.LevelBrush(s.Level, Palette, Palette.Foreground);
        _fill.Background = b.Charge == ChargeState.Charging ? Palette.Success : accent;
        _filled.Width = new GridLength(Math.Clamp(b.Percent, 0, 100), GridUnitType.Star);
        _empty.Width = new GridLength(100 - Math.Clamp(b.Percent, 0, 100), GridUnitType.Star);

        string when = s.ReadAt is { } at ? Time(at) : "";
        // Faded like on the taskbar while the device does not answer (yellow is for a low battery).
        _big.Opacity = s.Online ? 1 : BatteryText.AsleepOpacity;
        _fill.Opacity = _big.Opacity;
        string? charge = BatteryText.Charge(b.Charge);
        _status.Text = s.Online
            ? $"{(charge is null ? "" : charge + " · ")}{(s.Direct ? "kábelen · " : "")}{when} olvasva"
            : $"Most nem válaszol: alszik vagy ki van kapcsolva. Ez a {when} mért érték.";
        _note.Text = (b.Estimated ? "Becsült érték: ez az eszköz csak a szintet jelzi, százalékot nem. " : "") +
                     _look.Note + " A tálcán 20% alatt sárga, 10% alatt piros.";
    }

    /// <summary>"14:05-kor", or "tegnap 14:05-kor" / the date for an older reading.</summary>
    private static string Time(DateTime at)
    {
        var today = DateTime.Today;
        if (at.Date == today) return $"{at:HH:mm}-kor";
        if (at.Date == today.AddDays(-1)) return $"tegnap {at:HH:mm}-kor";
        return $"{at:yyyy. MM. dd. HH:mm}-kor";
    }
}
