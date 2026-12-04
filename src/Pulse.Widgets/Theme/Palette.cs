using System.Windows.Media;
using Microsoft.Win32;

namespace Pulse.Widgets.Theme;

/// <summary>Colors for one theme. All brushes are frozen, so any thread may use them.</summary>
public sealed class Palette
{
    private Palette(bool light)
    {
        IsLight = light;
        Foreground = Brush(light ? 0xFF1A1A1Au : 0xFFFFFFFFu);
        Secondary = Brush(light ? 0xA0000000u : 0xB0FFFFFFu);
        Track = Brush(light ? 0x24000000u : 0x2EFFFFFFu);
        Normal = Brush(light ? 0xFF005FB8u : 0xFF60CDFFu);
        Warning = Brush(light ? 0xFF9D5D00u : 0xFFFFC83Du);
        Critical = Brush(light ? 0xFFC42B1Cu : 0xFFFF6B6Bu);
        Send = Brush(light ? 0xFF8A3FC7u : 0xFFD59CFFu);
        HitTestable = Brush(0x01000000u);
        Hover = Brush(light ? 0x10000000u : 0x18FFFFFFu);
        Pressed = Brush(light ? 0x1C000000u : 0x26FFFFFFu);
        CardBackground = Brush(light ? 0x80FFFFFFu : 0x30FFFFFFu);
        CardBorder = Brush(light ? 0x14000000u : 0x14FFFFFFu);
        SolidFlyoutBackground = Brush(light ? 0xF5F3F3F3u : 0xF5202020u);
    }

    public static Palette Dark { get; } = new(false);
    public static Palette Light { get; } = new(true);

    public bool IsLight { get; }
    public SolidColorBrush Foreground { get; }
    public SolidColorBrush Secondary { get; }
    public SolidColorBrush Track { get; }
    public SolidColorBrush Normal { get; }
    public SolidColorBrush Warning { get; }
    public SolidColorBrush Critical { get; }
    public SolidColorBrush Send { get; }

    /// <summary>Alpha 1/255: invisible, but makes per-pixel layered windows receive clicks there.</summary>
    public SolidColorBrush HitTestable { get; }
    public SolidColorBrush Hover { get; }
    public SolidColorBrush Pressed { get; }
    public SolidColorBrush CardBackground { get; }
    public SolidColorBrush CardBorder { get; }
    public SolidColorBrush SolidFlyoutBackground { get; }

    /// <summary>Load color: normal under 70%, warning under 90%, critical above.</summary>
    public SolidColorBrush ForLoad(double percent) => percent >= 90 ? Critical : percent >= 70 ? Warning : Normal;

    /// <summary>The taskbar follows the "Windows mode" (SystemUsesLightTheme).</summary>
    public static Palette ForTaskbar() => ReadFlag("SystemUsesLightTheme") ? Light : Dark;

    /// <summary>App windows follow the "app mode" (AppsUseLightTheme).</summary>
    public static Palette ForApps() => ReadFlag("AppsUseLightTheme") ? Light : Dark;

    private static bool ReadFlag(string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue(name) is int v && v != 0;
        }
        catch
        {
            return false;
        }
    }

    private static SolidColorBrush Brush(uint argb)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        b.Freeze();
        return b;
    }
}
