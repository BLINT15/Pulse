using System.Windows.Media;

namespace Pulse.Media;

/// <summary>Picks an accent color from album art. Pure functions, unit tested.</summary>
public static class Accent
{
    private const int HueBuckets = 18; // 20 degrees each
    private const double MinSaturation = 0.22;
    private const double MinValue = 0.22;

    /// <summary>
    /// The dominant vivid color of a BGRA32 image: pixels are grouped by hue, weighted by
    /// saturation and brightness, and the heaviest group's average is returned. Null when the
    /// image is (nearly) grey, so callers can fall back to the theme color.
    /// </summary>
    public static Color? Pick(ReadOnlySpan<byte> bgra)
    {
        int pixels = bgra.Length / 4;
        if (pixels == 0) return null;

        Span<double> weight = stackalloc double[HueBuckets];
        Span<double> sumR = stackalloc double[HueBuckets];
        Span<double> sumG = stackalloc double[HueBuckets];
        Span<double> sumB = stackalloc double[HueBuckets];
        weight.Clear(); sumR.Clear(); sumG.Clear(); sumB.Clear();
        double total = 0;

        for (int i = 0; i < pixels; i++)
        {
            byte b = bgra[i * 4], g = bgra[i * 4 + 1], r = bgra[i * 4 + 2], a = bgra[i * 4 + 3];
            if (a < 128) continue;
            var (h, s, v) = ToHsv(r, g, b);
            if (s < MinSaturation || v < MinValue) continue;
            double w = s * v;
            int bucket = Math.Min(HueBuckets - 1, (int)(h / (360.0 / HueBuckets)));
            weight[bucket] += w;
            sumR[bucket] += r * w;
            sumG[bucket] += g * w;
            sumB[bucket] += b * w;
            total += w;
        }

        // Fewer than ~5% clearly colored pixels: treat as a grey cover.
        if (total < pixels * 0.05 * 0.35) return null;

        int best = 0;
        for (int i = 1; i < HueBuckets; i++)
            if (weight[i] > weight[best]) best = i;
        // Hue wraps around: red sits in both the first and the last bucket.
        int neighbour = weight[(best + 1) % HueBuckets] >= weight[(best + HueBuckets - 1) % HueBuckets]
            ? (best + 1) % HueBuckets
            : (best + HueBuckets - 1) % HueBuckets;
        double wSum = weight[best] + weight[neighbour];
        return Color.FromRgb(
            (byte)Math.Round((sumR[best] + sumR[neighbour]) / wSum),
            (byte)Math.Round((sumG[best] + sumG[neighbour]) / wSum),
            (byte)Math.Round((sumB[best] + sumB[neighbour]) / wSum));
    }

    /// <summary>The same hue, made readable on a dark (or light) background.</summary>
    public static Color ForBackground(Color color, bool darkBackground)
    {
        var (h, s, l) = ToHsl(color.R, color.G, color.B);
        s = Math.Max(s, 0.45);
        l = darkBackground ? Math.Clamp(l, 0.58, 0.74) : Math.Clamp(l, 0.32, 0.46);
        return FromHsl(h, s, l);
    }

    internal static (double H, double S, double V) ToHsv(byte r, byte g, byte b)
    {
        double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
        double max = Math.Max(rf, Math.Max(gf, bf)), min = Math.Min(rf, Math.Min(gf, bf));
        double delta = max - min;
        double h = Hue(rf, gf, bf, max, delta);
        return (h, max <= 0 ? 0 : delta / max, max);
    }

    internal static (double H, double S, double L) ToHsl(byte r, byte g, byte b)
    {
        double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
        double max = Math.Max(rf, Math.Max(gf, bf)), min = Math.Min(rf, Math.Min(gf, bf));
        double delta = max - min;
        double l = (max + min) / 2;
        double s = delta == 0 ? 0 : delta / (1 - Math.Abs(2 * l - 1));
        return (Hue(rf, gf, bf, max, delta), s, l);
    }

    internal static Color FromHsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s;
        double x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        double m = l - c / 2;
        var (r, g, b) = (h % 360) switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        static byte B(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return Color.FromRgb(B(r + m), B(g + m), B(b + m));
    }

    private static double Hue(double r, double g, double b, double max, double delta)
    {
        if (delta == 0) return 0;
        double h = max == r ? 60 * ((g - b) / delta % 6)
                 : max == g ? 60 * ((b - r) / delta + 2)
                 : 60 * ((r - g) / delta + 4);
        return h < 0 ? h + 360 : h;
    }
}
