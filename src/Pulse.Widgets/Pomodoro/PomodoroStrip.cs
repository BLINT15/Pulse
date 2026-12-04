using System.Windows;
using System.Windows.Media;
using Pulse.Core.Pomodoro;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Theme;

namespace Pulse.Widgets.Pomodoro;

public enum PomodoroPart { None, Toggle, Open }

/// <summary>Segoe Fluent Icons glyphs and Hungarian labels for the Pomodoro timer.</summary>
public static class PomodoroText
{
    public const string Play = "\uE768";
    public const string Pause = "\uE769";
    public const string Stopwatch = "\uE916";
    public const string Next = "\uE893";
    public const string Reset = "\uE72C";

    public static string Label(PomodoroState s) => s.Phase switch
    {
        PomodoroPhase.Idle => "Pomodoro",
        PomodoroPhase.Focus => s.Running ? "fókusz" : "fókusz – áll",
        PomodoroPhase.ShortBreak => s.Running ? "rövid szünet" : "rövid szünet – áll",
        PomodoroPhase.LongBreak => s.Running ? "hosszú szünet" : "hosszú szünet – áll",
        _ => "",
    };

    public static string PhaseName(PomodoroPhase phase) => phase switch
    {
        PomodoroPhase.Focus => "fókusz",
        PomodoroPhase.ShortBreak => "rövid szünet",
        PomodoroPhase.LongBreak => "hosszú szünet",
        _ => "Pomodoro",
    };

    public static Brush PhaseBrush(Palette palette, PomodoroState s) =>
        s.Phase == PomodoroPhase.Idle ? palette.Secondary : s.IsBreak ? palette.Success : palette.Normal;
}

/// <summary>Where each part goes, in DIPs; shared by drawing and hit testing.</summary>
internal readonly record struct PomodoroLayout(Rect Button, Rect Text)
{
    // Must match PomodoroWidget.Request.
    public const double FullWidth = 118;
    public const double CompactWidth = 82;
    public const double IconWidth = 36;

    private const double ButtonWidth = 30;

    public static PomodoroLayout Compute(SizeLevel level, double width, double height)
    {
        if (level is SizeLevel.Icon or SizeLevel.Hidden) return new PomodoroLayout(new Rect(3, 0, Math.Max(0, width - 6), height), Rect.Empty);
        var button = new Rect(3, 0, ButtonWidth, height);
        return new PomodoroLayout(button, new Rect(button.Right + 2, 0, Math.Max(0, width - button.Right - 8), height));
    }

    /// <summary>The icon level has room for one action only: it opens the panel.</summary>
    public PomodoroPart HitTest(Point p) => !Text.IsEmpty && Button.Contains(p) ? PomodoroPart.Toggle : PomodoroPart.Open;
}

/// <summary>Play/pause button, countdown and phase, and a progress line, in one OnRender pass.</summary>
internal sealed class PomodoroStrip : FrameworkElement
{
    public SizeLevel Level { get; set; } = SizeLevel.Full;
    public Palette Palette { get; set; } = Palette.Dark;
    public PomodoroState? State { get; set; }
    public PomodoroPart Hovered { get; set; }
    public PomodoroPart Pressed { get; set; }

    public PomodoroLayout CurrentLayout => PomodoroLayout.Compute(Level, ActualWidth, ActualHeight);

    protected override void OnRender(DrawingContext dc)
    {
        if (State is not { } s || Level == SizeLevel.Hidden || ActualHeight <= 0) return;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var layout = CurrentLayout;
        var accent = PomodoroText.PhaseBrush(Palette, s);

        if (layout.Text.IsEmpty && !IconChrome.Own)
            IconChrome.Draw(dc, RenderSize, Palette, Hovered == PomodoroPart.Open, Pressed == PomodoroPart.Open); // icon size, shared button style
        else if (Hovered == PomodoroPart.Open)
            StripDraw.Highlight(dc, Palette, layout.Text.IsEmpty ? layout.Button : Rect.Union(layout.Button, layout.Text), ActualHeight, Pressed == PomodoroPart.Open);
        else if (Hovered == PomodoroPart.Toggle)
            StripDraw.Highlight(dc, Palette, layout.Button, ActualHeight, Pressed == PomodoroPart.Toggle);

        if (layout.Text.IsEmpty)
        {
            // Icon level: a ring that fills up as the phase goes by.
            StripDraw.Ring(dc, layout.Button, s.Phase == PomodoroPhase.Idle ? 0 : s.Progress, Palette.Track, accent);
            string glyph = s.Phase == PomodoroPhase.Idle ? PomodoroText.Stopwatch : s.Running ? PomodoroText.Pause : PomodoroText.Play;
            StripDraw.Center(dc, StripDraw.Text(glyph, StripDraw.IconFace, 10, s.Running ? accent : Palette.Foreground, ppd), layout.Button);
            return;
        }

        StripDraw.Center(dc, StripDraw.Text(s.Running ? PomodoroText.Pause : PomodoroText.Play, StripDraw.IconFace, 14, Palette.Foreground, ppd), layout.Button);

        var time = StripDraw.Text(s.Clock, StripDraw.TimeFace, 14, s.Phase == PomodoroPhase.Idle ? Palette.Secondary : Palette.Foreground, ppd, layout.Text.Width);
        double barY = StripDraw.BarY(ActualHeight);
        if (Level == SizeLevel.Full)
        {
            var label = StripDraw.Text(PomodoroText.Label(s), StripDraw.LabelFace, 10, Palette.Secondary, ppd, layout.Text.Width);
            double total = label.Height + time.Height - 4;
            double top = Math.Max(1, (barY - total) / 2);
            dc.DrawText(label, new Point(layout.Text.Left, top));
            dc.DrawText(time, new Point(layout.Text.Left, top + label.Height - 4));
        }
        else
        {
            dc.DrawText(time, new Point(layout.Text.Left, Math.Max(1, (barY - time.Height) / 2 + 1)));
        }

        // Progress along the bottom, in the phase's color.
        StripDraw.Bar(dc, Palette, layout.Text, ActualHeight, s.Phase == PomodoroPhase.Idle ? 0 : s.Progress, accent);
    }
}
