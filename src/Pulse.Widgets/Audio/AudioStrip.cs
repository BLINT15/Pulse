using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Pulse.Media.Audio;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Theme;

namespace Pulse.Widgets.Audio;

public enum AudioPart { None, Open, Microphone }

/// <summary>Segoe Fluent Icons glyphs for audio things.</summary>
public static class AudioGlyphs
{
    public const string Speakers = "";
    public const string Headphones = "";
    public const string Headset = "";
    public const string Display = "";
    public const string Volume = "";
    public const string Muted = "";
    public const string Microphone = "";
    public const string MicrophoneOff = "";
    public const string Check = "";

    public static string ForKind(EndpointKind kind) => kind switch
    {
        EndpointKind.Speakers => Speakers,
        EndpointKind.Headphones => Headphones,
        EndpointKind.Headset => Headset,
        EndpointKind.Display => Display,
        EndpointKind.Microphone => Microphone,
        _ => Volume,
    };

    /// <summary>Speaker with 0-3 waves by level, or crossed out when muted.</summary>
    public static string ForLevel(float level, bool muted) => muted ? Muted : level switch
    {
        <= 0.001f => "",
        < 0.34f => "",
        < 0.67f => "",
        _ => "",
    };
}

/// <summary>Where each part of the audio widget goes, in DIPs; shared by drawing and hit testing.</summary>
internal readonly record struct AudioLayout(Rect Output, Rect Text, Rect Microphone)
{
    // Must match AudioWidget.Request.
    public const double FullWidth = 176;
    public const double CompactWidth = 68;
    public const double IconWidth = 36;

    private const double Button = 30;

    public static AudioLayout Compute(SizeLevel level, double width, double height, bool hasMicrophone)
    {
        var output = new Rect(3, 0, Button, height);
        if (level is SizeLevel.Icon or SizeLevel.Hidden || !hasMicrophone && level == SizeLevel.Compact)
            return new AudioLayout(output, Rect.Empty, Rect.Empty);
        var mic = new Rect(width - 3 - Button, 0, Button, height);
        if (level == SizeLevel.Compact) return new AudioLayout(output, Rect.Empty, mic);
        double textLeft = output.Right + 2;
        double textRight = hasMicrophone ? mic.Left - 2 : width - 6;
        return new AudioLayout(output, new Rect(textLeft, 0, Math.Max(0, textRight - textLeft), height), hasMicrophone ? mic : Rect.Empty);
    }

    public AudioPart HitTest(Point p) => Microphone.Contains(p) ? AudioPart.Microphone : AudioPart.Open;
}

/// <summary>Output icon, its name and volume, and the microphone button, in one OnRender pass.</summary>
internal sealed class AudioStrip : FrameworkElement
{
    private static readonly Typeface NameFace = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface DetailFace = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface IconFace = new(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    public SizeLevel Level { get; set; } = SizeLevel.Full;
    public Palette Palette { get; set; } = Palette.Dark;
    public AudioState State { get; set; } = AudioState.Empty;
    public AudioPart Hovered { get; set; }
    public AudioPart Pressed { get; set; }

    public AudioLayout CurrentLayout => AudioLayout.Compute(Level, ActualWidth, ActualHeight, State.Input is not null);

    protected override void OnRender(DrawingContext dc)
    {
        if (State.Output is not { } output || Level == SizeLevel.Hidden || ActualHeight <= 0) return;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var layout = CurrentLayout;

        if (Level == SizeLevel.Icon && !IconChrome.Own)
        {
            IconChrome.Draw(dc, RenderSize, Palette, Hovered == AudioPart.Open, Pressed == AudioPart.Open); // shared button style
        }
        else if (Hovered == AudioPart.Open)
        {
            var area = layout.Text.IsEmpty ? layout.Output : Rect.Union(layout.Output, layout.Text);
            Highlight(dc, area, Pressed == AudioPart.Open);
        }
        if (Hovered == AudioPart.Microphone && !layout.Microphone.IsEmpty) Highlight(dc, layout.Microphone, Pressed == AudioPart.Microphone);

        // Output: the device's icon; crossed-out speaker when muted.
        string glyph = output.Muted ? AudioGlyphs.Muted : AudioGlyphs.ForKind(output.Kind);
        Center(dc, Text(glyph, IconFace, 15, output.Muted ? Palette.Secondary : Palette.Foreground, ppd), layout.Output);

        if (!layout.Text.IsEmpty && layout.Text.Width > 12)
        {
            var name = Text(output.Name, NameFace, 12, Palette.Foreground, ppd, layout.Text.Width);
            var detail = Text(output.Muted ? "némítva" : $"{output.Volume * 100:0}%", DetailFace, 11, Palette.Secondary, ppd, layout.Text.Width);
            double total = name.Height + detail.Height - 2;
            double y = (ActualHeight - total) / 2;
            dc.DrawText(name, new Point(layout.Text.Left, y));
            dc.DrawText(detail, new Point(layout.Text.Left, y + name.Height - 2));
        }

        if (State.Input is { } mic)
        {
            if (!layout.Microphone.IsEmpty)
            {
                Center(dc, Text(mic.Muted ? AudioGlyphs.MicrophoneOff : AudioGlyphs.Microphone, IconFace, 14,
                    mic.Muted ? Palette.Critical : Palette.Foreground, ppd), layout.Microphone);
            }
            else if (mic.Muted)
            {
                // Icon level: a red dot on the output icon says "microphone muted".
                dc.DrawEllipse(Palette.Critical, null, new Point(layout.Output.Right - 6, layout.Output.Top + ActualHeight * 0.28), 3, 3);
            }
        }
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
