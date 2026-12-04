using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Pulse.Core.Pomodoro;
using Pulse.Core.Settings;
using Pulse.Widgets.Pomodoro;

namespace Pulse.Widgets.Flyouts;

/// <summary>Pomodoro panel: the countdown, start/pause, skip, reset, and today's count.</summary>
public sealed class PomodoroFlyout : FlyoutWindow
{
    public const double FlyoutWidth = 300;

    private readonly PomodoroService _pomodoro;
    private readonly Func<PomodoroSettings> _settings;
    private readonly TextBlock _phase, _clock, _summary, _plan;
    private readonly Border _progressFill, _progressTrack;
    private readonly Border _toggle;
    private readonly TextBlock _toggleText;
    private PomodoroState? _pending;
    private int _scheduled;

    /// <param name="settings">The current durations (for the "25 / 5 / 15 perc" line).</param>
    /// <param name="openSettings">Opens the Pomodoro settings page; null hides the button.</param>
    public PomodoroFlyout(PomodoroService pomodoro, Func<PomodoroSettings> settings, Action? openSettings)
        : base("Pomodoro", "Pulse – Pomodoro", FlyoutWidth)
    {
        _pomodoro = pomodoro;
        _settings = settings;

        var title = Text("Pomodoro", 12, FontWeights.Normal, Palette.Secondary);
        title.Margin = new Thickness(2, 0, 2, 10);

        _phase = Text("", 13, FontWeights.SemiBold, Palette.Secondary);
        _clock = Text("", 44, FontWeights.SemiBold, Palette.Foreground, DisplayFont);
        _clock.Margin = new Thickness(0, -4, 0, 2);
        _progressFill = new Border { CornerRadius = new CornerRadius(2), Height = 4, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        _progressTrack = new Border { CornerRadius = new CornerRadius(2), Height = 4, Background = Palette.Track, Child = _progressFill, Margin = new Thickness(0, 2, 0, 12) };
        _progressTrack.SizeChanged += (_, _) => Render(_pomodoro.State);

        _toggle = FlyoutButton("", () => _pomodoro.Toggle(), size: 13);
        _toggleText = (TextBlock)_toggle.Child;
        _toggle.MinWidth = 110;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(_toggle);
        var skip = FlyoutButton("Kihagyás", () => _pomodoro.Skip(), new Thickness(6, 0, 0, 0));
        skip.ToolTip = "A mostani szakasz azonnal véget ér, és jön a következő";
        buttons.Children.Add(skip);
        var reset = FlyoutButton("Újra", () => _pomodoro.Reset(), new Thickness(6, 0, 0, 0));
        reset.ToolTip = "Vissza az elejére: teljes fókuszidő, új kör";
        buttons.Children.Add(reset);

        _summary = Note("");
        _summary.Margin = new Thickness(0, 10, 0, 0);
        _plan = Note("");

        var card = Card(_phase, _clock, _progressTrack, buttons, _summary, _plan);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 6) };
        if (openSettings is not null) footer.Children.Add(FlyoutButton("Beállítások", () => { HideFlyout(); openSettings(); }));

        var stack = new StackPanel();
        stack.Children.Add(title);
        stack.Children.Add(card);
        stack.Children.Add(footer);
        Content = new Border { Padding = new Thickness(14, 12, 14, 6), Child = stack };
    }

    protected override void BeforeShow() => Render(_pomodoro.State);

    protected override void StartUpdates()
    {
        _pomodoro.Changed += OnChanged;
        Render(_pomodoro.State);
    }

    protected override void StopUpdates() => _pomodoro.Changed -= OnChanged;

    private void OnChanged(PomodoroState state)
    {
        Volatile.Write(ref _pending, state);
        if (Interlocked.Exchange(ref _scheduled, 1) == 0)
            Dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _scheduled, 0);
                if (Volatile.Read(ref _pending) is { } s) Render(s);
            }, DispatcherPriority.Normal);
    }

    private void Render(PomodoroState s)
    {
        var accent = PomodoroText.PhaseBrush(Palette, s);
        _phase.Text = s.Phase == PomodoroPhase.Idle ? "Kezdheted, ha készen állsz" : PomodoroText.Label(s);
        _phase.Foreground = s.Phase == PomodoroPhase.Idle ? Palette.Secondary : accent;
        _clock.Text = s.Clock;
        _progressFill.Background = accent;
        _progressFill.Width = Math.Max(0, _progressTrack.ActualWidth * (s.Phase == PomodoroPhase.Idle ? 0 : s.Progress));
        _toggleText.Text = s.Running ? "Megállítás" : s.Phase == PomodoroPhase.Idle ? "Indítás" : "Folytatás";

        var p = _settings();
        string cycle = $"{s.FocusInCycle}/{s.LongBreakEvery} a hosszú szünetig";
        _summary.Text = s.CompletedToday == 0 ? $"Ma még nincs kész fókusz · {cycle}" : $"Ma {s.CompletedToday} fókusz kész · {cycle}";
        _plan.Text = $"{p.FocusMinutes} perc fókusz · {p.ShortBreakMinutes} / {p.LongBreakMinutes} perc szünet";
    }
}
