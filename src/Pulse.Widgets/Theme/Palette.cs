using System.Collections.Concurrent;
using System.Windows.Media;
using Microsoft.Win32;
using Pulse.Core;
using Pulse.Core.Settings;

namespace Pulse.Widgets.Theme;

/// <summary>
/// Colors for one theme. All brushes are frozen, so any thread may use them. Palettes are cached:
/// asking again with the same theme and accent returns the same instance, so callers can compare
/// references to see whether anything changed.
/// </summary>
public sealed class Palette
{
    private const uint PulseBlueDark = 0x60CDFF;  // on dark backgrounds
    private const uint PulseBlueLight = 0x005FB8; // on light backgrounds
    private const uint DarkBackground = 0x202020;
    private const uint LightBackground = 0xF3F3F3;

    /// <summary>Text and bars in the accent color must stay readable (WCAG AA for text).</summary>
    private const double MinAccentContrast = 4.5;

    private static readonly ConcurrentDictionary<(bool Light, uint Normal), Palette> Cache = new();
    private static volatile ThemeChoice _panelTheme = ThemeChoice.System;
    private static volatile AccentChoice _accent = AccentChoice.Pulse;

    private Palette(bool light, uint normal)
    {
        IsLight = light;
        Foreground = Brush(light ? 0xFF1A1A1Au : 0xFFFFFFFFu);
        Secondary = Brush(light ? 0xA0000000u : 0xB0FFFFFFu);
        Track = Brush(light ? 0x24000000u : 0x2EFFFFFFu);
        Normal = Brush(0xFF000000u | normal);
        Warning = Brush(light ? 0xFF9D5D00u : 0xFFFFC83Du);
        Critical = Brush(light ? 0xFFC42B1Cu : 0xFFFF6B6Bu);
        Send = Brush(light ? 0xFF8A3FC7u : 0xFFD59CFFu);
        Success = Brush(light ? 0xFF0F7B0Fu : 0xFF6CCB5Fu);
        HitTestable = Brush(0x01000000u);
        Hover = Brush(light ? 0x10000000u : 0x18FFFFFFu);
        Pressed = Brush(light ? 0x1C000000u : 0x26FFFFFFu);
        CardBackground = Brush(light ? 0x80FFFFFFu : 0x30FFFFFFu);
        CardBorder = Brush(light ? 0x14000000u : 0x14FFFFFFu);
        SolidFlyoutBackground = Brush(light ? 0xF5F3F3F3u : 0xF5202020u);
        SeparatorColor = light ? Color.FromArgb(0x3D, 0, 0, 0) : Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF);
    }

    /// <summary>The default (Pulse blue) palettes.</summary>
    public static Palette Dark { get; } = Cache.GetOrAdd((false, PulseBlueDark), k => new Palette(k.Light, k.Normal));
    public static Palette Light { get; } = Cache.GetOrAdd((true, PulseBlueLight), k => new Palette(k.Light, k.Normal));

    public bool IsLight { get; }
    public SolidColorBrush Foreground { get; }
    public SolidColorBrush Secondary { get; }
    public SolidColorBrush Track { get; }
    public SolidColorBrush Normal { get; }
    public SolidColorBrush Warning { get; }
    public SolidColorBrush Critical { get; }
    public SolidColorBrush Send { get; }

    /// <summary>Green, as Windows' "success" color (Pomodoro breaks).</summary>
    public SolidColorBrush Success { get; }

    /// <summary>Alpha 1/255: invisible, but makes per-pixel layered windows receive clicks there.</summary>
    public SolidColorBrush HitTestable { get; }
    public SolidColorBrush Hover { get; }
    public SolidColorBrush Pressed { get; }
    public SolidColorBrush CardBackground { get; }
    public SolidColorBrush CardBorder { get; }
    public SolidColorBrush SolidFlyoutBackground { get; }

    /// <summary>The thin line between taskbar widgets (it fades out at both ends).</summary>
    public Color SeparatorColor { get; }

    /// <summary>Load color: normal under 70%, warning under 90%, critical above.</summary>
    public SolidColorBrush ForLoad(double percent) => percent >= 90 ? Critical : percent >= 70 ? Warning : Normal;

    /// <summary>The user's choices (settings): theme of the panels, color of the bars. Any thread.</summary>
    public static void Configure(ThemeChoice panelTheme, AccentChoice accent)
    {
        _panelTheme = panelTheme;
        _accent = accent;
    }

    /// <summary>Taskbar widgets and on-screen indicators: always the taskbar's "Windows mode" (SystemUsesLightTheme).</summary>
    public static Palette ForTaskbar() => For(ReadFlag("SystemUsesLightTheme"));

    /// <summary>Panels: the theme chosen in the settings, by default the "app mode" (AppsUseLightTheme).</summary>
    public static Palette ForPanels() => For(PanelsAreLight());

    public static bool PanelsAreLight() => _panelTheme switch
    {
        ThemeChoice.Light => true,
        ThemeChoice.Dark => false,
        _ => ReadFlag("AppsUseLightTheme"),
    };

    private static Palette For(bool light)
    {
        if (_accent == AccentChoice.Pulse || AccentFor(light) is not { } accent) return light ? Light : Dark;
        uint normal = ColorMath.EnsureContrast(accent, light ? LightBackground : DarkBackground, MinAccentContrast);
        return Cache.GetOrAdd((light, normal), k => new Palette(k.Light, k.Normal));
    }

    /// <summary>
    /// The Windows accent in the shade Windows itself uses for the theme (AccentLight2 on dark,
    /// AccentDark1 on light), read from the registry: cheap enough for every theme check, and no
    /// WinRT call on the taskbar thread.
    /// </summary>
    private static uint? AccentFor(bool light)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent");
            if (key?.GetValue("AccentPalette") is not byte[] { Length: >= 28 } palette) return null;
            int i = (light ? 4 : 1) * 4; // RGBA entries: Light3, Light2, Light1, Accent, Dark1, Dark2, Dark3
            return (uint)(palette[i] << 16 | palette[i + 1] << 8 | palette[i + 2]);
        }
        catch
        {
            return null;
        }
    }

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
