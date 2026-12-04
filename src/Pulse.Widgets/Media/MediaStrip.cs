using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Pulse.Core.Settings;
using Pulse.Media;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Theme;

namespace Pulse.Widgets.Media;

public enum MediaPart { None, Open, Previous, PlayPause, Next }

/// <summary>Where each part of the media widget goes, in DIPs. Shared by drawing and hit testing.</summary>
internal readonly record struct MediaLayout(Rect Cover, Rect Text, Rect Visualizer, Rect Previous, Rect PlayPause, Rect Next)
{
    // Widths in DIPs; must match MediaWidget.Request.
    public const double FullWidth = 340;
    public const double CompactWidth = 210;
    public const double IconWidth = 44;

    private const double Pad = 6;
    private const double Button = 28;
    public const double VisualizerWidth = AudioBars.BarCount * AudioBars.Pitch - 1;
    public const double CompactVisualizerWidth = AudioBars.CompactBarCount * AudioBars.Pitch - 1;

    /// <summary>The widget's width at a level; without the transport buttons it is narrower by their width.</summary>
    public static double Width(SizeLevel level, bool buttons) => level switch
    {
        SizeLevel.Full => buttons ? FullWidth : FullWidth - 3 * Button,
        SizeLevel.Compact => buttons ? CompactWidth : CompactWidth - Button,
        SizeLevel.Icon => IconWidth,
        _ => 0,
    };

    /// <param name="bars">
    /// The visualizer keeps its room whether something plays or not (paused, the bars rest), so
    /// the title does not jump. Compact: half as many bars.
    /// </param>
    /// <param name="buttons">Previous / play-pause / next (Full) or play-pause (Compact) at the right end.</param>
    public static MediaLayout Compute(SizeLevel level, double width, double height, bool bars, bool buttons)
    {
        double cover = Math.Max(16, height - 8);
        double top = (height - cover) / 2;
        var coverRect = new Rect(Pad, top, cover, cover);
        if (level is SizeLevel.Icon or SizeLevel.Hidden)
            return new MediaLayout(coverRect, Rect.Empty, Rect.Empty, Rect.Empty, Rect.Empty, Rect.Empty);

        double right = width - 4;
        Rect next = Rect.Empty, play = Rect.Empty, previous = Rect.Empty, viz = Rect.Empty;
        double edge; // where the bars (or the text) end on the right
        if (buttons && level == SizeLevel.Full)
        {
            next = new Rect(right - Button, 0, Button, height);
            play = new Rect(next.Left - Button, 0, Button, height);
            previous = new Rect(play.Left - Button, 0, Button, height);
            edge = previous.Left - 6;
        }
        else if (buttons)
        {
            play = new Rect(right - Button, 0, Button, height);
            edge = play.Left - 6;
        }
        else
        {
            edge = width - 8;
        }

        double textRight = buttons ? edge + 2 : edge;
        if (bars)
        {
            double barsWidth = level == SizeLevel.Full ? VisualizerWidth : CompactVisualizerWidth;
            viz = new Rect(edge - barsWidth, height * 0.2, barsWidth, height * 0.6);
            textRight = viz.Left - 8;
        }
        double textLeft = coverRect.Right + 8;
        var text = new Rect(textLeft, 0, Math.Max(0, textRight - textLeft), height);
        return new MediaLayout(coverRect, text, viz, previous, play, next);
    }

    public MediaPart HitTest(Point p)
    {
        if (Previous.Contains(p)) return MediaPart.Previous;
        if (PlayPause.Contains(p)) return MediaPart.PlayPause;
        if (Next.Contains(p)) return MediaPart.Next;
        return MediaPart.Open;
    }
}

/// <summary>
/// Cover, title / artist and the transport buttons, drawn in one OnRender pass. Re-rendered
/// only when the track, play state, hover or size changes (the bars are a separate element).
/// </summary>
internal sealed class MediaStrip : FrameworkElement
{
    private const string GlyphPrevious = "\uE892";
    private const string GlyphNext = "\uE893";
    private const string GlyphPlay = "\uE768";
    private const string GlyphPause = "\uE769";

    private static readonly Typeface TitleFace = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface ArtistFace = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface IconFace = new(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface NoteFace = new(new FontFamily("Segoe UI Symbol"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    public SizeLevel Level { get; set; } = SizeLevel.Full;
    public Palette Palette { get; set; } = Palette.Dark;
    public MediaSnapshot? Media { get; set; }
    public MediaPart Hovered { get; set; }
    public MediaPart Pressed { get; set; }

    /// <summary>Settings: without the visualizer its room goes to the title.</summary>
    public bool ShowVisualizer { get; set; } = true;

    /// <summary>Settings: the transport buttons (off: the widget is narrower, the panel keeps them).</summary>
    public bool ShowButtons { get; set; } = true;

    public MediaLayout CurrentLayout => MediaLayout.Compute(Level, ActualWidth, ActualHeight, ShowVisualizer, ShowButtons);

    protected override void OnRender(DrawingContext dc)
    {
        if (Media is not { } m || Level == SizeLevel.Hidden || ActualHeight <= 0) return;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var layout = CurrentLayout;

        // Icon only, in the shared button style: the cover, smaller, inside the button shape.
        if (Level == SizeLevel.Icon && !IconChrome.Own)
        {
            IconChrome.Draw(dc, RenderSize, Palette, Hovered == MediaPart.Open, Pressed == MediaPart.Open);
            var shape = IconChrome.Shape(RenderSize);
            bool round = IconChrome.Style == IconStyle.Circle;
            var inner = Rect.Inflate(shape, round ? -5 : -6, round ? -5 : -6);
            if (inner.Width >= 8) DrawCover(dc, m, inner, round ? inner.Width / 2 : 4, ppd);
            return;
        }

        // Hover highlight on the "open" area (cover + text).
        if (Hovered == MediaPart.Open)
        {
            var area = layout.Text.IsEmpty ? layout.Cover : Rect.Union(layout.Cover, layout.Text);
            area.Inflate(3, 0);
            area = new Rect(area.X, 2, area.Width, Math.Max(0, ActualHeight - 4));
            dc.DrawRoundedRectangle(Pressed == MediaPart.Open ? Palette.Pressed : Palette.Hover, null, area, 4, 4);
        }

        DrawCover(dc, m, layout.Cover, 4, ppd);

        // Title and artist, one line each, trimmed.
        if (!layout.Text.IsEmpty && layout.Text.Width > 12)
        {
            var title = Text(m.Title.Length > 0 ? m.Title : m.AppName, TitleFace, 12, Palette.Foreground, ppd, layout.Text.Width);
            var artist = m.Artist.Length > 0 ? Text(m.Artist, ArtistFace, 11, Palette.Secondary, ppd, layout.Text.Width) : null;
            double total = title.Height + (artist is null ? 0 : artist.Height - 2);
            double y = (ActualHeight - total) / 2;
            dc.DrawText(title, new Point(layout.Text.Left, y));
            if (artist is not null) dc.DrawText(artist, new Point(layout.Text.Left, y + title.Height - 2));
        }

        DrawButton(dc, layout.Previous, MediaPart.Previous, GlyphPrevious, m.CanPrevious, 12, ppd);
        DrawButton(dc, layout.PlayPause, MediaPart.PlayPause, m.IsPlaying ? GlyphPause : GlyphPlay, m.CanPlayPause, 14, ppd);
        DrawButton(dc, layout.Next, MediaPart.Next, GlyphNext, m.CanNext, 12, ppd);
    }

    /// <summary>The cover, rounded (a circle when the radius is half the side), or a note glyph when the app sends none.</summary>
    private void DrawCover(DrawingContext dc, MediaSnapshot m, Rect cover, double radius, double ppd)
    {
        dc.PushClip(new RectangleGeometry(cover, radius, radius));
        if (m.Cover is { } image)
        {
            dc.DrawImage(image, cover);
        }
        else
        {
            dc.DrawRectangle(Palette.Track, null, cover);
            var note = Text("♪", NoteFace, cover.Height * 0.5, Palette.Secondary, ppd);
            dc.DrawText(note, new Point(cover.Left + (cover.Width - note.Width) / 2, cover.Top + (cover.Height - note.Height) / 2));
        }
        dc.Pop();
    }

    private void DrawButton(DrawingContext dc, Rect rect, MediaPart part, string glyph, bool enabled, double size, double ppd)
    {
        if (rect.IsEmpty) return;
        if (enabled && Hovered == part)
        {
            var bg = new Rect(rect.X + 1, 4, rect.Width - 2, Math.Max(0, ActualHeight - 8));
            dc.DrawRoundedRectangle(Pressed == part ? Palette.Pressed : Palette.Hover, null, bg, 4, 4);
        }
        var text = Text(glyph, IconFace, size, enabled ? Palette.Foreground : Palette.Track, ppd);
        dc.DrawText(text, new Point(rect.Left + (rect.Width - text.Width) / 2, (ActualHeight - text.Height) / 2));
    }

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

/// <summary>
/// The visualizer: bars growing from the middle, re-rendered per frame. <see cref="BarCount"/> of
/// them, or <see cref="CompactBarCount"/> in a compact widget (each the louder of two bands).
/// With all levels at zero (nothing plays) they rest as a row of dots.
/// </summary>
internal sealed class AudioBars : FrameworkElement
{
    public const int BarCount = Pulse.Media.Audio.AudioVisualizer.BandCount;
    public const int CompactBarCount = BarCount / 2;

    /// <summary>Bar width plus the gap, in DIPs.</summary>
    public const double Pitch = 3;

    private float[] _levels = new float[BarCount];

    public Brush Fill { get; set; } = Palette.Dark.Normal;

    /// <summary><see cref="BarCount"/> or <see cref="CompactBarCount"/>.</summary>
    public int Count { get; set; } = BarCount;

    public void SetLevels(float[] levels)
    {
        _levels = levels;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double h = ActualHeight;
        if (h <= 0) return;
        double mid = h / 2;
        int group = Count >= _levels.Length || Count <= 0 ? 1 : Math.Max(1, _levels.Length / Count);
        for (int i = 0; i < Count; i++)
        {
            float level = 0;
            for (int k = i * group; k < (i + 1) * group && k < _levels.Length; k++) level = Math.Max(level, _levels[k]);
            double bar = Math.Max(1.5, level * h);
            dc.DrawRoundedRectangle(Fill, null, new Rect(i * Pitch, mid - bar / 2, Pitch - 1, bar), 1, 1);
        }
    }
}
