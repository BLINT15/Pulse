using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Pulse.Core.Dates;
using Pulse.Core.Settings;
using Pulse.Widgets.Dates;

namespace Pulse.Widgets.Flyouts;

/// <summary>
/// The date countdown panel: the taskbar's date large, to the second, then the other dates; a
/// click on one puts it on the taskbar. The dates are edited on the settings page.
/// </summary>
public sealed class CountdownFlyout : FlyoutWindow
{
    public const double FlyoutWidth = 320;

    private readonly CountdownService _countdown;
    private readonly Action<string?> _choose;
    private readonly Action _openSettings;
    private readonly TextBlock _name, _big, _date, _choice;
    private readonly Border _nearest;
    private readonly Border _main;
    private readonly StackPanel _list;
    private readonly Border _empty;
    private readonly DispatcherTimer _second;
    private readonly Dictionary<string, TextBlock> _rowTimes = [];
    private string _rowKey = "";
    private CountdownSnapshot? _pending;
    private int _scheduled;

    /// <param name="choose">Puts a date (its id) on the taskbar; null: the nearest one.</param>
    /// <param name="openSettings">Opens the countdown settings page (the dates are edited there).</param>
    public CountdownFlyout(CountdownService countdown, Action<string?> choose, Action openSettings)
        : base("Countdown", "Pulse – Visszaszámláló", FlyoutWidth)
    {
        _countdown = countdown;
        _choose = choose;
        _openSettings = openSettings;

        var title = Text("Visszaszámláló", 12, FontWeights.Normal, Palette.Secondary);
        title.Margin = new Thickness(2, 0, 2, 10);

        _name = Text("", 13, FontWeights.SemiBold, Palette.Normal);
        _name.TextTrimming = TextTrimming.CharacterEllipsis;
        _big = Text("", 32, FontWeights.SemiBold, Palette.Foreground, DisplayFont);
        _big.Margin = new Thickness(0, -2, 0, 0);
        _date = Small("");
        _choice = Small("");
        _choice.VerticalAlignment = VerticalAlignment.Center;
        _nearest = FlyoutButton("Legközelebbi", () => _choose(null), new Thickness(8, 0, 0, 0));
        _nearest.ToolTip = "A tálcán mindig a legközelebbi dátum látsszon";
        DockPanel.SetDock(_nearest, Dock.Right);
        var choiceRow = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        choiceRow.Children.Add(_nearest);
        choiceRow.Children.Add(_choice);
        _main = Card(_name, _big, _date, choiceRow);

        _list = new StackPanel();

        var add = FlyoutButton("Dátum hozzáadása", Edit);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Margin = new Thickness(0, 10, 0, 0);
        _empty = Card(Note("Még nincs dátum. Add meg, mihez számoljon vissza (név, nap és időpont), és a tálcán mindig látni fogod."), add);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 6) };
        footer.Children.Add(FlyoutButton("Dátumok szerkesztése", Edit));

        var stack = new StackPanel();
        stack.Children.Add(title);
        stack.Children.Add(_empty);
        stack.Children.Add(_main);
        stack.Children.Add(_list);
        stack.Children.Add(footer);
        Content = new Border { Padding = new Thickness(14, 12, 14, 6), Child = stack };

        // The panel counts the seconds whatever the taskbar's format.
        _second = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (_, _) => Render(_countdown.State), Dispatcher);
    }

    protected override void BeforeShow() => Render(_countdown.State);

    protected override void StartUpdates()
    {
        _countdown.Changed += OnChanged;
        Render(_countdown.State);
        // On the second, so the seconds change together with the clock's.
        var now = DateTime.Now;
        _second.Interval = TimeSpan.FromMilliseconds(1015 - now.Millisecond);
        _second.Start();
    }

    protected override void StopUpdates()
    {
        _countdown.Changed -= OnChanged;
        _second.Stop();
    }

    private void Edit()
    {
        HideFlyout();
        _openSettings();
    }

    private void OnChanged(CountdownSnapshot state)
    {
        Volatile.Write(ref _pending, state);
        if (Interlocked.Exchange(ref _scheduled, 1) == 0)
            Dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _scheduled, 0);
                if (Volatile.Read(ref _pending) is { } s) Render(s);
            }, DispatcherPriority.Normal);
    }

    private void Render(CountdownSnapshot s)
    {
        if (_second.IsEnabled && _second.Interval != TimeSpan.FromSeconds(1)) _second.Interval = TimeSpan.FromSeconds(1);

        bool any = s.Shown is not null;
        _empty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        _main.Visibility = any ? Visibility.Visible : Visibility.Collapsed;

        if (s.Shown is { } shown)
        {
            _name.Text = CountdownGlyphs.Label(shown);
            _name.Foreground = shown.Passed ? Palette.Success : Palette.Normal;
            _big.Text = CountdownText.Long(shown.Remaining, CountdownFormat.Seconds);
            _date.Text = CountdownText.Date(shown.Target) + (shown.Event.Yearly ? " · évente" : "");
            bool chosen = s.Settings.Shown is not null;
            _choice.Text = chosen ? "Kiválasztva a tálcára" : "A tálcán a legközelebbi dátum látszik";
            _nearest.Visibility = chosen ? Visibility.Visible : Visibility.Collapsed;
        }

        // The other dates: rebuilt when the list changes, otherwise only their times.
        var others = s.Items.Where(i => !ReferenceEquals(i, s.Shown)).ToList();
        string key = string.Join('|', others.Select(i => $"{i.Event.Id}:{i.Passed}:{i.Event.Name}:{i.Target:O}")) + "#" + s.Settings.Format;
        if (key != _rowKey)
        {
            _rowKey = key;
            BuildRows(others);
            Dispatcher.BeginInvoke(Refit, DispatcherPriority.Loaded);
        }
        foreach (var item in others)
            if (_rowTimes.TryGetValue(item.Event.Id, out var time))
                time.Text = (item.Passed ? "+" : "") + CountdownText.Long(item.Remaining, s.Settings.Format);
    }

    private void BuildRows(IReadOnlyList<CountdownItem> others)
    {
        _list.Children.Clear();
        _rowTimes.Clear();
        if (others.Count == 0) return;

        var rows = new StackPanel();
        foreach (var item in others)
        {
            var name = Text(CountdownText.Label(item), 13, FontWeights.Normal, item.Passed ? Palette.Secondary : Palette.Foreground);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var date = Small(CountdownText.MediumDate(item.Target) + (item.Event.Yearly ? " · évente" : ""));
            var left = new StackPanel();
            left.Children.Add(name);
            left.Children.Add(date);

            var time = Text("", 13, FontWeights.SemiBold, item.Passed ? Palette.Secondary : Palette.Foreground);
            time.VerticalAlignment = VerticalAlignment.Center;
            time.Margin = new Thickness(10, 0, 0, 0);
            DockPanel.SetDock(time, Dock.Right);
            _rowTimes[item.Event.Id] = time;

            var dock = new DockPanel();
            dock.Children.Add(time);
            dock.Children.Add(left);
            var row = new Border
            {
                CornerRadius = new CornerRadius(4),
                Background = Palette.HitTestable,
                Padding = new Thickness(8, 5, 8, 6),
                Cursor = Cursors.Hand,
                Child = dock,
                ToolTip = "Ez látsszon a tálcán",
            };
            string id = item.Event.Id;
            row.MouseEnter += (_, _) => row.Background = Palette.Hover;
            row.MouseLeave += (_, _) => row.Background = Palette.HitTestable;
            row.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                _choose(id);
            };
            rows.Children.Add(row);
        }

        var header = Small("A többi dátum");
        header.Margin = new Thickness(8, 0, 0, 4);
        var card = Card(header, rows);
        card.Padding = new Thickness(4, 8, 4, 6);
        _list.Children.Add(card);
    }
}
