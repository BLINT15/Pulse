using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Pulse.Core.Settings;
using Pulse.Core.Timers;
using Pulse.Widgets.Timers;

namespace Pulse.Widgets.Flyouts;

/// <summary>
/// The stopwatch and timer panel: a switch between the two; the stopwatch with tenths and laps;
/// the timer with its progress, quick lengths and a box for any length.
/// </summary>
public sealed class TimerFlyout : FlyoutWindow
{
    public const double FlyoutWidth = 300;

    private const int LapsShown = 5;
    private static readonly int[] QuickMinutes = [1, 3, 5, 10, 15, 30, 60];

    private readonly TimerService _timers;
    private readonly Border _stopwatchTab, _timerTab;
    private readonly Border _stopwatchCard, _timerCard;
    private readonly TextBlock _swState, _swClock, _tState, _tClock, _tLength, _hint;
    private readonly Border _swToggle, _swLap, _tToggle;
    private readonly StackPanel _laps;
    private readonly Border _progressFill, _progressTrack;
    private readonly TextBox _custom;
    private readonly TextBlock _customHint;
    private readonly DispatcherTimer _fast;
    private TimerMode _tab;
    private int _lapCount = -1;
    private TimerSnapshot? _pending;
    private int _scheduled;

    /// <param name="openSettings">Opens the timer settings page; null hides the button.</param>
    public TimerFlyout(TimerService timers, Action? openSettings)
        : base("Timer", "Pulse – Időzítő", FlyoutWidth)
    {
        _timers = timers;
        _tab = timers.State.Shown;

        var title = Text("Stopper és időzítő", 12, FontWeights.Normal, Palette.Secondary);
        title.Margin = new Thickness(2, 0, 2, 10);

        // The switch: two halves of one rounded box.
        _stopwatchTab = Tab("Stopper", TimerMode.Stopwatch);
        _timerTab = Tab("Időzítő", TimerMode.Timer);
        var tabs = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 8) };
        tabs.Children.Add(_stopwatchTab);
        tabs.Children.Add(_timerTab);

        // Stopwatch.
        _swState = Text("", 13, FontWeights.SemiBold, Palette.Secondary);
        _swClock = Text("", 40, FontWeights.SemiBold, Palette.Foreground, DisplayFont);
        _swClock.Margin = new Thickness(0, -4, 0, 8);
        _swToggle = FlyoutButton("", () => _timers.ToggleStopwatch(), size: 13);
        _swToggle.MinWidth = 104;
        _swLap = FlyoutButton("Kör", () => _timers.Lap(), new Thickness(6, 0, 0, 0));
        _swLap.ToolTip = "Részidő: az eddig eltelt idő a listába kerül";
        var swReset = FlyoutButton("Nullázás", () => _timers.ResetStopwatch(), new Thickness(6, 0, 0, 0));
        var swButtons = Row(_swToggle, _swLap, swReset);
        _laps = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        _stopwatchCard = Card(_swState, _swClock, swButtons, _laps);

        // Timer.
        _tState = Text("", 13, FontWeights.SemiBold, Palette.Secondary);
        _tClock = Text("", 40, FontWeights.SemiBold, Palette.Foreground, DisplayFont);
        _tClock.Margin = new Thickness(0, -4, 0, 2);
        _progressFill = new Border { CornerRadius = new CornerRadius(2), Height = 4, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        _progressTrack = new Border { CornerRadius = new CornerRadius(2), Height = 4, Background = Palette.Track, Child = _progressFill, Margin = new Thickness(0, 2, 0, 10) };
        _progressTrack.SizeChanged += (_, _) => Render(_timers.State);
        _tToggle = FlyoutButton("", () => _timers.ToggleTimer(), size: 13);
        _tToggle.MinWidth = 104;
        var more = FlyoutButton("+1 perc", () => _timers.AddTime(TimeSpan.FromMinutes(1)), new Thickness(6, 0, 0, 0));
        more.ToolTip = "Egy perccel több; lejárt időzítőnél újabb egy perc";
        var tReset = FlyoutButton("Újra", () => _timers.ResetTimer(), new Thickness(6, 0, 0, 0));
        tReset.ToolTip = "Vissza a teljes időre, megállítva";
        var tButtons = Row(_tToggle, more, tReset);
        _tLength = Small("");
        _tLength.Margin = new Thickness(0, 8, 0, 0);

        var quick = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (int minutes in QuickMinutes)
        {
            var chip = FlyoutButton(minutes == 60 ? "1 óra" : $"{minutes} perc", () => _timers.SetTimer(TimeSpan.FromMinutes(minutes), start: true), new Thickness(0, 0, 6, 6));
            chip.ToolTip = $"{(minutes == 60 ? "1 óra" : $"{minutes} perc")}, és indul";
            quick.Children.Add(chip);
        }

        _custom = new TextBox
        {
            FontFamily = TextFont,
            FontSize = 13,
            Foreground = Palette.Foreground,
            CaretBrush = Palette.Foreground,
            Background = Palette.HitTestable,
            BorderBrush = Palette.CardBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 4, 6, 4),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        _customHint = Text("Saját idő, pl. 7:30 vagy 1h 30m", 12.5, FontWeights.Normal, Palette.Secondary);
        _customHint.IsHitTestVisible = false;
        _customHint.Margin = new Thickness(9, 0, 0, 0);
        _customHint.VerticalAlignment = VerticalAlignment.Center;
        _hint = Note("Egy szám perc; 7:30 perc és másodperc; 1h 30m, 90s is jó.");
        _hint.Margin = new Thickness(0, 6, 0, 0);
        _custom.TextChanged += (_, _) =>
        {
            _customHint.Visibility = _custom.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _hint.Foreground = Palette.Secondary;
        };
        _custom.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            StartCustom();
        };
        var customBox = new Grid();
        customBox.Children.Add(_custom);
        customBox.Children.Add(_customHint);
        var go = FlyoutButton("Indítás", StartCustom, new Thickness(6, 0, 0, 0));
        DockPanel.SetDock(go, Dock.Right);
        var customRow = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
        customRow.Children.Add(go);
        customRow.Children.Add(customBox);
        _timerCard = Card(_tState, _tClock, _progressTrack, tButtons, _tLength, quick, customRow, _hint);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 6) };
        if (openSettings is not null) footer.Children.Add(FlyoutButton("Beállítások", () => { HideFlyout(); openSettings(); }));

        var stack = new StackPanel();
        stack.Children.Add(title);
        stack.Children.Add(tabs);
        stack.Children.Add(_stopwatchCard);
        stack.Children.Add(_timerCard);
        stack.Children.Add(footer);
        Content = new Border { Padding = new Thickness(14, 12, 14, 6), Child = stack };

        // Tenths of a second, only while the stopwatch runs in view.
        _fast = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Render, (_, _) => Tenths(), Dispatcher);
    }

    protected override void BeforeShow() => Render(_timers.State);

    protected override void StartUpdates()
    {
        _timers.Changed += OnChanged;
        Render(_timers.State);
    }

    protected override void StopUpdates()
    {
        _timers.Changed -= OnChanged;
        _fast.Stop();
    }

    private void StartCustom()
    {
        if (TimeText.ParseLength(_custom.Text) is { } length)
        {
            _timers.SetTimer(length, start: true);
            _custom.Text = "";
            Keyboard.ClearFocus();
        }
        else
        {
            _hint.Foreground = Palette.Critical;
        }
    }

    private Border Tab(string text, TimerMode mode)
    {
        var tab = FlyoutButton(text, () =>
        {
            _tab = mode;
            _timers.SetMode(mode); // remembered; renders through Changed
        });
        tab.Padding = new Thickness(10, 6, 10, 7);
        tab.CornerRadius = mode == TimerMode.Stopwatch ? new CornerRadius(4, 0, 0, 4) : new CornerRadius(0, 4, 4, 0);
        return tab;
    }

    private static StackPanel Row(params UIElement[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var child in children) row.Children.Add(child);
        return row;
    }

    private void OnChanged(TimerSnapshot state)
    {
        Volatile.Write(ref _pending, state);
        if (Interlocked.Exchange(ref _scheduled, 1) == 0)
            Dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _scheduled, 0);
                if (Volatile.Read(ref _pending) is { } s) Render(s);
            }, DispatcherPriority.Normal);
    }

    private void Render(TimerSnapshot s)
    {
        bool stopwatch = _tab == TimerMode.Stopwatch;
        SetTab(_stopwatchTab, stopwatch);
        SetTab(_timerTab, !stopwatch);
        bool resized = SetVisible(_stopwatchCard, stopwatch) | SetVisible(_timerCard, !stopwatch);

        // Stopwatch.
        var w = s.Stopwatch;
        _swState.Text = w.Running ? "Fut" : w.IsIdle ? "Indíthatod" : "Megállítva";
        _swState.Foreground = w.Running ? Palette.Normal : Palette.Secondary;
        _swClock.Text = TimeText.ElapsedTenths(w.Elapsed);
        ((TextBlock)_swToggle.Child).Text = w.Running ? "Megállítás" : w.IsIdle ? "Indítás" : "Folytatás";
        _swLap.Opacity = w.Running ? 1 : 0.45;
        if (w.Laps.Count != _lapCount)
        {
            _lapCount = w.Laps.Count;
            RenderLaps(w);
            resized = true;
        }
        if (stopwatch && w.Running && IsVisible) _fast.Start();
        else _fast.Stop();

        // Timer.
        var t = s.Timer;
        var accent = t.Finished ? Palette.Warning : Palette.Normal;
        _tState.Text = t.Finished ? "Lejárt" : t.Running ? "Fut" : t.IsIdle ? "Indíthatod" : "Megállítva";
        _tState.Foreground = t.Finished || t.Running ? accent : Palette.Secondary;
        _tClock.Text = TimeText.Remaining(t.Remaining);
        _tClock.Foreground = t.Finished ? accent : Palette.Foreground;
        _progressFill.Background = accent;
        _progressFill.Width = Math.Max(0, _progressTrack.ActualWidth * (t.Finished ? 1 : t.IsIdle ? 0 : t.Progress));
        ((TextBlock)_tToggle.Child).Text = t.Running ? "Megállítás" : t.Finished ? "Újraindítás" : t.IsIdle ? "Indítás" : "Folytatás";
        _tLength.Text = $"Hossza: {TimeText.Length(t.Length)}";

        if (resized) Dispatcher.BeginInvoke(Refit, DispatcherPriority.Loaded);
    }

    private void RenderLaps(StopwatchState w)
    {
        _laps.Children.Clear();
        _laps.Visibility = w.Laps.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        for (int i = w.Laps.Count - 1; i >= Math.Max(0, w.Laps.Count - LapsShown); i--)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = Small($"{i + 1}. kör");
            var length = Text(TimeText.ElapsedTenths(w.LapLength(i)), 12.5, FontWeights.SemiBold, Palette.Foreground);
            var total = Small(TimeText.ElapsedTenths(w.Laps[i]));
            Grid.SetColumn(length, 1);
            Grid.SetColumn(total, 2);
            row.Children.Add(name);
            row.Children.Add(length);
            row.Children.Add(total);
            _laps.Children.Add(row);
        }
        if (w.Laps.Count > LapsShown) _laps.Children.Add(Small($"…és még {w.Laps.Count - LapsShown} korábbi kör"));
    }

    private void Tenths()
    {
        var w = _timers.State.Stopwatch;
        _swClock.Text = TimeText.ElapsedTenths(w.Elapsed);
        if (!w.Running) _fast.Stop();
    }

    private void SetTab(Border tab, bool selected)
    {
        tab.BorderBrush = selected ? Palette.Normal : Palette.CardBorder;
        tab.BorderThickness = new Thickness(selected ? 1.5 : 1);
        ((TextBlock)tab.Child).FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
    }

    /// <summary>True when the visibility changed (the panel's height with it).</summary>
    private static bool SetVisible(UIElement element, bool visible)
    {
        var v = visible ? Visibility.Visible : Visibility.Collapsed;
        if (element.Visibility == v) return false;
        element.Visibility = v;
        return true;
    }
}
