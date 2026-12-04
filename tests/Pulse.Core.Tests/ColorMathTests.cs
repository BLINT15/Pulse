namespace Pulse.Core.Tests;

public class ColorMathTests
{
    [Fact]
    public void Black_on_white_is_21_to_1()
    {
        Assert.Equal(21.0, ColorMath.ContrastRatio(0x000000, 0xFFFFFF), 3);
        Assert.Equal(1.0, ColorMath.ContrastRatio(0x808080, 0x808080), 3);
    }

    [Fact]
    public void Readable_color_is_kept()
    {
        Assert.Equal(0x60CDFFu, ColorMath.EnsureContrast(0x60CDFF, 0x202020, 4.5)); // Pulse blue on dark
    }

    [Fact]
    public void Dark_gray_accent_is_lightened_on_a_dark_background()
    {
        // This machine's accent (AccentLight2 #595959) on the dark taskbar: 2.3:1 only.
        uint fixedColor = ColorMath.EnsureContrast(0x595959, 0x202020, 4.5);

        Assert.True(ColorMath.ContrastRatio(fixedColor, 0x202020) >= 4.5);
        Assert.True(ColorMath.Luminance(fixedColor) > ColorMath.Luminance(0x595959));
        Assert.True(ColorMath.ContrastRatio(fixedColor, 0x202020) < 6); // just enough, not white
    }

    [Fact]
    public void Light_accent_is_darkened_on_a_light_background()
    {
        uint fixedColor = ColorMath.EnsureContrast(0x99EBFF, 0xF3F3F3, 4.5);

        Assert.True(ColorMath.ContrastRatio(fixedColor, 0xF3F3F3) >= 4.5);
        Assert.True(ColorMath.Luminance(fixedColor) < ColorMath.Luminance(0x99EBFF));
    }

    [Fact]
    public void Mixing_keeps_the_hue_direction()
    {
        Assert.Equal(0x808080u, ColorMath.Mix(0x000000, 0xFFFFFF, 0.5));
        Assert.Equal(0xFF0000u, ColorMath.Mix(0xFF0000, 0x00FF00, 0));
    }
}
