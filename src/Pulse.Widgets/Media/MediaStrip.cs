using System.Globalization;
using System.Windows;
using System.Windows.Media;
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
    public const double VisualizerWidth = AudioBars.BarCount * 3 - 1;

    /// <param name="playing">The visualizer only takes room while something plays; otherwise the text gets it.</param>
    public static MediaLayout Compute(SizeLevel level, double width, double height, bool playing)
    {
        double cover = Math.Max(16, height - 8);
        double top = (height - cover) / 2;
        var coverRect = new Rect(Pad, top, cover, cover);
        if (level is SizeLevel.Icon or SizeLevel.Hidden)
            return new MediaLayout(coverRect, Rect.Empty, Rect.Empty, Rect.Empty, Rect.Empty, Rect.Empty);

        double right = width - 4;
        Rect next = Rect.Empty, previous = Rect.Empty, viz = Rect.Empty;
        if (level == SizeLevel.Full)
        {
            next = new Rect(right - Button, 0, Button, height);
            var play = new Rect(next.Left - Button, 0, Button, height);
            previous = new Rect(play.Left - Button, 0, Button, height);
            double textRight = previous.Left - 4;
            if (playing)
            {
                viz = new Rect(previous.Left - 6 - VisualizerWidth, height * 0.2, VisualizerWidth, height * 0.6);
                textRight = viz.Left - 8;
            }
            double textLeft = coverRect.Right + 8;
            var text = new Rect(textLeft, 0, Math.Max(0, textRight - textLeft), height);
            return new MediaLayout(coverRect, text, viz, previous, play, next);
        }
        else
        {
            var play = new Rect(right - Button, 0, Button, height);
            double textLeft = coverRect.Right + 8;
            var text = new Rect(textLeft, 0, Math.Max(0, play.Left - 4 - textLeft), height);
            return new MediaLayout(coverRect, text, viz, previous, play, next);
        }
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

    public MediaLayout CurrentLayout => MediaLayout.Compute(Level, ActualWidth, ActualHeight, ShowVisualizer && Media?.IsPlaying == true);

    protected override void OnRender(DrawingContext dc)
    {
        if (Media is not { } m || Level == SizeLevel.Hidden || ActualHeight <= 0) return;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var layout = CurrentLayout;

        // Hover highlight on the "open" area (cover + text).
        if (Hovered == MediaPart.Open)
        {
            var area = layout.Text.IsEmpty ? layout.Cover : Rect.Union(layout.Cover, layout.Text);
            area.Inflate(3, 0);
            area = new Rect(area.X, 2, area.Width, Math.Max(0, ActualHeight - 4));
            dc.DrawRoundedRectangle(Pressed == MediaPart.Open ? Palette.Pressed : Palette.Hover, null, area, 4, 4);
        }

        // Cover (rounded), or a note glyph when the app sends none.
        var cover = layout.Cover;
        dc.PushClip(new RectangleGeometry(cover, 4, 4));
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

/// <summary>The visualizer: <see cref="BarCount"/> bars growing from the middle. Re-rendered per frame.</summary>
internal sealed class AudioBars : FrameworkElement
{
    public const int BarCount = Pulse.Media.Audio.AudioVisualizer.BandCount;

    private float[] _levels = new float[BarCount];

    public Brush Fill { get; set; } = Palette.Dark.Normal;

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
        for (int i = 0; i < BarCount && i < _levels.Length; i++)
        {
            double bar = Math.Max(1.5, _levels[i] * h);
            dc.DrawRoundedRectangle(Fill, null, new Rect(i * 3, mid - bar / 2, 2, bar), 1, 1);
        }
    }
}
