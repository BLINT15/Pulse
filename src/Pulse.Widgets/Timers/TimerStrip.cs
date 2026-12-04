using System.Windows;
using System.Windows.Media;
using Pulse.Core.Settings;
using Pulse.Core.Timers;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Theme;

namespace Pulse.Widgets.Timers;

public enum TimerPart { None, Toggle, Open }

/// <summary>Segoe Fluent Icons glyphs and Hungarian labels for the stopwatch and the timer.</summary>
public static class TimerText
{
    public const string Play = "\uE768";
    public const string Pause = "\uE769";
    public const string Stopwatch = "\uE916";
    public const string Clock = "\uE121";
    public const string Bell = "\uEA8F";

    /// <summary>The widget's and the settings page's icon.</summary>
    public const string Glyph = "\uE121";

    /// <summary>"stopper", "időzítő – áll", "lejárt".</summary>
    public static string Label(TimerSnapshot s) => s.Shown == TimerMode.Timer
        ? s.Timer switch
        {
            { Finished: true } => "lejárt",
            { Running: true } => "időzítő",
            { IsIdle: true } => "időzítő",
            _ => "időzítő – áll",
        }
        : s.Stopwatch switch
        {
            { Running: true } => "stopper",
            { IsIdle: true } => "stopper",
            _ => "stopper – áll",
        };

    /// <summary>The shown clock: time gone by, or time left.</summary>
    public static string Time(TimerSnapshot s) => s.Shown == TimerMode.Timer ? TimeText.Remaining(s.Timer.Remaining) : TimeText.Elapsed(s.Stopwatch.Elapsed);

    public static bool Running(TimerSnapshot s) => s.Shown == TimerMode.Timer ? s.Timer.Running : s.Stopwatch.Running;

    public static bool Idle(TimerSnapshot s) => s.Shown == TimerMode.Timer ? s.Timer.IsIdle : s.Stopwatch.IsIdle;

    /// <summary>The line along the bottom: the timer's progress, or the stopwatch's seconds in the current minute.</summary>
    public static double Progress(TimerSnapshot s) => s.Shown == TimerMode.Timer
        ? (s.Timer.IsIdle ? 0 : s.Timer.Progress)
        : Math.Floor(s.Stopwatch.Elapsed.TotalSeconds % 60 + 1e-9) / 60;

    public static Brush Accent(Palette palette, TimerSnapshot s) =>
        s.Shown == TimerMode.Timer && s.Timer.Finished ? palette.Warning : Idle(s) ? palette.Secondary : palette.Normal;
}

/// <summary>Where each part goes, in DIPs; shared by drawing and hit testing.</summary>
internal readonly record struct TimerLayout(Rect Button, Rect Text)
{
    // Must match TimerWidget.Request.
    public const double FullWidth = 118;
    public const double CompactWidth = 82;
    public const double IconWidth = 36;

    private const double ButtonWidth = 30;

    public static TimerLayout Compute(SizeLevel level, double width, double height)
    {
        if (level is SizeLevel.Icon or SizeLevel.Hidden) return new TimerLayout(new Rect(3, 0, Math.Max(0, width - 6), height), Rect.Empty);
        var button = new Rect(3, 0, ButtonWidth, height);
        return new TimerLayout(button, new Rect(button.Right + 2, 0, Math.Max(0, width - button.Right - 8), height));
    }

    /// <summary>The icon level has room for one action only: it opens the panel.</summary>
    public TimerPart HitTest(Point p) => !Text.IsEmpty && Button.Contains(p) ? TimerPart.Toggle : TimerPart.Open;
}

/// <summary>Play/pause button, the clock and what it is, and a line along the bottom, in one OnRender pass.</summary>
internal sealed class TimerStrip : FrameworkElement
{
    public SizeLevel Level { get; set; } = SizeLevel.Full;
    public Palette Palette { get; set; } = Palette.Dark;
    public TimerSnapshot? State { get; set; }
    public TimerPart Hovered { get; set; }
    public TimerPart Pressed { get; set; }

    public TimerLayout CurrentLayout => TimerLayout.Compute(Level, ActualWidth, ActualHeight);

    protected override void OnRender(DrawingContext dc)
    {
        if (State is not { } s || Level == SizeLevel.Hidden || ActualHeight <= 0) return;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var layout = CurrentLayout;
        var accent = TimerText.Accent(Palette, s);
        bool running = TimerText.Running(s);
        bool finished = s.Shown == TimerMode.Timer && s.Timer.Finished;

        if (layout.Text.IsEmpty && !IconChrome.Own)
            IconChrome.Draw(dc, RenderSize, Palette, Hovered == TimerPart.Open, Pressed == TimerPart.Open);
        else if (Hovered == TimerPart.Open)
            StripDraw.Highlight(dc, Palette, layout.Text.IsEmpty ? layout.Button : Rect.Union(layout.Button, layout.Text), ActualHeight, Pressed == TimerPart.Open);
        else if (Hovered == TimerPart.Toggle)
            StripDraw.Highlight(dc, Palette, layout.Button, ActualHeight, Pressed == TimerPart.Toggle);

        if (layout.Text.IsEmpty)
        {
            StripDraw.Ring(dc, layout.Button, finished ? 1 : TimerText.Progress(s), Palette.Track, accent);
            string glyph = finished ? TimerText.Bell
                : running ? TimerText.Pause
                : !TimerText.Idle(s) ? TimerText.Play
                : s.Shown == TimerMode.Timer ? TimerText.Clock : TimerText.Stopwatch;
            StripDraw.Center(dc, StripDraw.Text(glyph, StripDraw.IconFace, 10, running || finished ? accent : Palette.Foreground, ppd), layout.Button);
            return;
        }

        StripDraw.Center(dc, StripDraw.Text(running ? TimerText.Pause : TimerText.Play, StripDraw.IconFace, 14, Palette.Foreground, ppd), layout.Button);

        var time = StripDraw.Text(TimerText.Time(s), StripDraw.TimeFace, 14,
            finished ? accent : TimerText.Idle(s) ? Palette.Secondary : Palette.Foreground, ppd, layout.Text.Width);
        double barY = StripDraw.BarY(ActualHeight);
        if (Level == SizeLevel.Full)
        {
            var label = StripDraw.Text(TimerText.Label(s), StripDraw.LabelFace, 10, finished ? accent : Palette.Secondary, ppd, layout.Text.Width);
            double total = label.Height + time.Height - 4;
            double top = Math.Max(1, (barY - total) / 2);
            dc.DrawText(label, new Point(layout.Text.Left, top));
            dc.DrawText(time, new Point(layout.Text.Left, top + label.Height - 4));
        }
        else
        {
            dc.DrawText(time, new Point(layout.Text.Left, Math.Max(1, (barY - time.Height) / 2 + 1)));
        }

        StripDraw.Bar(dc, Palette, layout.Text, ActualHeight, finished ? 1 : TimerText.Progress(s), accent);
    }
}
