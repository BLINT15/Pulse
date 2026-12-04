using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Pulse.Core.Settings;
using Pulse.Widgets.Theme;

namespace Pulse.App.Settings;

/// <summary>
/// One button style as it looks on the taskbar: a piece of taskbar (light or dark, like the real
/// one) with the clipboard icon, the widget that is always an icon, in that style.
/// </summary>
internal sealed class IconStylePreview(IconStyle style) : FrameworkElement
{
    private const string Glyph = "\uE77F";
    private const double Cell = 40; // a widget's height on a 48 DIP taskbar

    private static readonly Typeface IconFace = new(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < Cell || ActualHeight < Cell) return;
        var palette = Palette.ForTaskbar();
        var taskbar = new SolidColorBrush(palette.IsLight ? Color.FromRgb(0xEE, 0xEE, 0xEE) : Color.FromRgb(0x1C, 0x1C, 0x1C));
        taskbar.Freeze();
        dc.DrawRoundedRectangle(taskbar, null, new Rect(RenderSize), 6, 6);

        dc.PushTransform(new TranslateTransform(Math.Round((ActualWidth - Cell) / 2), Math.Round((ActualHeight - Cell) / 2)));
        IconChrome.Draw(dc, new Size(Cell, Cell), palette, style, hovered: false, pressed: false);
        var icon = new FormattedText(Glyph, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, IconFace, 15, palette.Foreground,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(icon, new Point(Math.Round((Cell - icon.Width) / 2), Math.Round((Cell - icon.Height) / 2)));
        dc.Pop();
    }
}
