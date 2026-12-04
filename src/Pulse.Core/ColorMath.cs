namespace Pulse.Core;

/// <summary>
/// WCAG contrast for 0xRRGGBB colors, and nudging a color until it reads well on a background
/// (a user's accent color may be too dark for a dark taskbar, or too light for a light one).
/// </summary>
public static class ColorMath
{
    /// <summary>Relative luminance (0 = black, 1 = white).</summary>
    public static double Luminance(uint rgb)
    {
        static double Channel(uint value)
        {
            double c = value / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel((rgb >> 16) & 0xFF) + 0.7152 * Channel((rgb >> 8) & 0xFF) + 0.0722 * Channel(rgb & 0xFF);
    }

    /// <summary>Contrast ratio, 1 (none) to 21 (black on white).</summary>
    public static double ContrastRatio(uint a, uint b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>
    /// The color itself when it already has <paramref name="minRatio"/> against the background;
    /// otherwise mixed toward white (dark background) or black (light background), in small steps,
    /// just enough to get there. Keeps the hue as far as possible.
    /// </summary>
    public static uint EnsureContrast(uint rgb, uint background, double minRatio)
    {
        rgb &= 0xFFFFFF;
        if (ContrastRatio(rgb, background) >= minRatio) return rgb;
        uint target = Luminance(background) < 0.5 ? 0xFFFFFFu : 0x000000u;
        for (int step = 1; step <= 20; step++)
        {
            uint mixed = Mix(rgb, target, step / 20.0);
            if (ContrastRatio(mixed, background) >= minRatio) return mixed;
        }
        return target;
    }

    /// <summary>Linear mix in sRGB space: amount 0 = <paramref name="a"/>, 1 = <paramref name="b"/>.</summary>
    public static uint Mix(uint a, uint b, double amount)
    {
        uint Channel(int shift)
        {
            double x = (a >> shift) & 0xFF, y = (b >> shift) & 0xFF;
            return (uint)Math.Round(x + (y - x) * amount) << shift;
        }
        return Channel(16) | Channel(8) | Channel(0);
    }
}
