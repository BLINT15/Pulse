using System.Globalization;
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
    private static readonly Typeface TimeFace = new(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface LabelFace = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface IconFace = new(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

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
            Highlight(dc, layout.Text.IsEmpty ? layout.Button : Rect.Union(layout.Button, layout.Text), Pressed == PomodoroPart.Open);
        else if (Hovered == PomodoroPart.Toggle)
            Highlight(dc, layout.Button, Pressed == PomodoroPart.Toggle);

        if (layout.Text.IsEmpty)
        {
            DrawRing(dc, layout.Button, s, accent);
            string glyph = s.Phase == PomodoroPhase.Idle ? PomodoroText.Stopwatch : s.Running ? PomodoroText.Pause : PomodoroText.Play;
            Center(dc, Text(glyph, IconFace, 10, s.Running ? accent : Palette.Foreground, ppd), layout.Button);
            return;
        }

        Center(dc, Text(s.Running ? PomodoroText.Pause : PomodoroText.Play, IconFace, 14, Palette.Foreground, ppd), layout.Button);

        var time = Text(s.Clock, TimeFace, 14, s.Phase == PomodoroPhase.Idle ? Palette.Secondary : Palette.Foreground, ppd, layout.Text.Width);
        double barHeight = 3;
        double barY = ActualHeight - 6 - barHeight / 2;
        if (Level == SizeLevel.Full)
        {
            var label = Text(PomodoroText.Label(s), LabelFace, 10, Palette.Secondary, ppd, layout.Text.Width);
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
        var track = new Rect(layout.Text.Left, barY, Math.Max(0, layout.Text.Width - 2), barHeight);
        dc.DrawRoundedRectangle(Palette.Track, null, track, 1.5, 1.5);
        if (s.Phase != PomodoroPhase.Idle && s.Progress > 0)
            dc.DrawRoundedRectangle(accent, null, new Rect(track.X, barY, Math.Max(barHeight, track.Width * s.Progress), barHeight), 1.5, 1.5);
    }

    /// <summary>Icon level: a ring that fills up as the phase goes by.</summary>
    private void DrawRing(DrawingContext dc, Rect area, PomodoroState s, Brush accent)
    {
        double radius = Math.Min(area.Width, area.Height) / 2 - 7;
        if (radius < 4) return;
        var center = new Point(area.Left + area.Width / 2, area.Top + area.Height / 2);
        var trackPen = new Pen(Palette.Track, 2.5);
        dc.DrawEllipse(null, trackPen, center, radius, radius);
        double progress = s.Phase == PomodoroPhase.Idle ? 0 : s.Progress;
        if (progress <= 0) return;
        var pen = new Pen(accent, 2.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (progress >= 0.999)
        {
            dc.DrawEllipse(null, pen, center, radius, radius);
            return;
        }
        double angle = progress * 2 * Math.PI;
        var start = new Point(center.X, center.Y - radius);
        var end = new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle));
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(start, false, false);
            ctx.ArcTo(end, new Size(radius, radius), 0, progress > 0.5, SweepDirection.Clockwise, true, false);
        }
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    private void Highlight(DrawingContext dc, Rect area, bool pressed)
    {
        var r = new Rect(area.X, 4, area.Width, Math.Max(0, ActualHeight - 8));
        dc.DrawRoundedRectangle(pressed ? Palette.Pressed : Palette.Hover, null, r, 4, 4);
    }

    private static void Center(DrawingContext dc, FormattedText text, Rect area) =>
        dc.DrawText(text, new Point(area.Left + (area.Width - text.Width) / 2, area.Top + (area.Height - text.Height) / 2));

    private static FormattedText Text(string text, Typeface face, double size, Brush brush, double ppd, double maxWidth = 0)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, brush, ppd);
        if (maxWidth > 0)
        {
            ft.MaxTextWidth = maxWidth;
            ft.MaxLineCount = 1;
            ft.Trimming = TextTrimming.CharacterEllipsis;
        }
        return ft;
    }
}
