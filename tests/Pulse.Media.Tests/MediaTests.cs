using System.Buffers.Binary;
using System.Windows.Media;
using Pulse.Media;
using Pulse.Media.Audio;

namespace Pulse.Media.Tests;

public class SpectrumTests
{
    private const int Rate = 48000;

    private static float[] Sine(double hz, int count, float amplitude = 0.5f)
    {
        var s = new float[count];
        for (int i = 0; i < count; i++) s[i] = amplitude * (float)Math.Sin(2 * Math.PI * hz * i / Rate);
        return s;
    }

    [Fact]
    public void Fft_finds_a_sine_in_its_bin()
    {
        var fft = new Fft(1024);
        var re = new float[1024];
        var im = new float[1024];
        // 10 full cycles over 1024 samples -> exactly bin 10.
        for (int i = 0; i < 1024; i++) re[i] = (float)Math.Cos(2 * Math.PI * 10 * i / 1024);

        fft.Transform(re, im);

        int peak = Enumerable.Range(0, 512).MaxBy(k => re[k] * re[k] + im[k] * im[k]);
        Assert.Equal(10, peak);
        Assert.Equal(512, Math.Sqrt(re[10] * re[10] + im[10] * im[10]), 1);
    }

    [Fact]
    public void Bands_cover_the_spectrum_without_overlap()
    {
        var analyzer = new SpectrumAnalyzer(20);
        analyzer.SetSampleRate(Rate);

        var bins = analyzer.BandBins;
        Assert.Equal(20, bins.Count);
        Assert.True(bins[0].From >= 1);
        for (int b = 0; b < bins.Count; b++)
        {
            Assert.True(bins[b].To > bins[b].From);
            if (b > 0) Assert.True(bins[b].From >= bins[b - 1].To);
        }
        Assert.True(bins[^1].To <= analyzer.FftSize / 2);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(1000)]
    [InlineData(6000)]
    public void A_tone_lights_up_its_own_band_most(double hz)
    {
        var analyzer = new SpectrumAnalyzer(20);
        analyzer.SetSampleRate(Rate);
        var ring = new SampleRing(8192);
        ring.Write(Sine(hz, 4096));
        var levels = new float[20];

        for (int frame = 0; frame < 5; frame++) analyzer.Process(ring, levels);

        double binHz = (double)Rate / analyzer.FftSize;
        int expected = analyzer.BandBins.Select((b, i) => (b, i)).First(x => hz / binHz >= x.b.From - 1 && hz / binHz < x.b.To + 1).i;
        int loudest = Array.IndexOf(levels, levels.Max());
        Assert.InRange(loudest, expected - 1, expected + 1);
        Assert.True(levels[loudest] > 0.8f);
    }

    [Fact]
    public void Silence_makes_the_bars_fall_to_zero()
    {
        var analyzer = new SpectrumAnalyzer(20);
        analyzer.SetSampleRate(Rate);
        var ring = new SampleRing(8192);
        ring.Write(Sine(440, 4096));
        var levels = new float[20];
        analyzer.Process(ring, levels);
        Assert.Contains(levels, l => l > 0.5f);

        ring.WriteSilence(8192);
        bool any = true;
        for (int frame = 0; frame < 60 && any; frame++) any = analyzer.Process(ring, levels);

        Assert.False(any);
        Assert.All(levels, l => Assert.Equal(0f, l));
    }

    [Fact]
    public void Auto_gain_makes_quiet_music_visible()
    {
        var analyzer = new SpectrumAnalyzer(20);
        analyzer.SetSampleRate(Rate);
        var ring = new SampleRing(8192);
        ring.Write(Sine(1000, 4096, amplitude: 0.01f)); // about -40 dBFS
        var levels = new float[20];

        for (int frame = 0; frame < 5; frame++) analyzer.Process(ring, levels);

        Assert.True(levels.Max() > 0.8f);
    }

    [Fact]
    public void Ring_returns_the_latest_samples_in_order()
    {
        var ring = new SampleRing(8);
        ring.Write([1, 2, 3, 4, 5, 6]);
        ring.Write([7, 8, 9, 10]);
        var dest = new float[5];

        ring.CopyLatest(dest);

        Assert.Equal(new float[] { 6, 7, 8, 9, 10 }, dest);
    }

    [Fact]
    public void Backoff_doubles_and_caps()
    {
        Assert.Equal(TimeSpan.Zero, Backoff.Delay(0));
        Assert.Equal(TimeSpan.FromMilliseconds(250), Backoff.Delay(1));
        Assert.Equal(TimeSpan.FromMilliseconds(500), Backoff.Delay(2));
        Assert.Equal(TimeSpan.FromSeconds(4), Backoff.Delay(5));
        Assert.Equal(TimeSpan.FromSeconds(15), Backoff.Delay(30));
    }
}

public class AudioFormatTests
{
    private static byte[] WaveFormatExtensible(int channels, int rate, int bits, uint subFormatTag)
    {
        var w = new byte[40];
        BinaryPrimitives.WriteUInt16LittleEndian(w, 0xFFFE);
        BinaryPrimitives.WriteUInt16LittleEndian(w.AsSpan(2), (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(w.AsSpan(4), (uint)rate);
        BinaryPrimitives.WriteUInt32LittleEndian(w.AsSpan(8), (uint)(rate * channels * bits / 8));
        BinaryPrimitives.WriteUInt16LittleEndian(w.AsSpan(12), (ushort)(channels * bits / 8));
        BinaryPrimitives.WriteUInt16LittleEndian(w.AsSpan(14), (ushort)bits);
        BinaryPrimitives.WriteUInt16LittleEndian(w.AsSpan(16), 22);
        BinaryPrimitives.WriteUInt32LittleEndian(w.AsSpan(24), subFormatTag);
        return w;
    }

    [Fact]
    public void Parses_the_usual_float_mix_format()
    {
        var f = AudioFormat.Parse(WaveFormatExtensible(2, 48000, 32, 3));

        Assert.Equal(new AudioFormat(48000, 2, 8, SampleType.Float32), f);
    }

    [Fact]
    public void Parses_pcm16_and_rejects_unknown()
    {
        Assert.Equal(SampleType.Int16, AudioFormat.Parse(WaveFormatExtensible(2, 44100, 16, 1))!.Type);
        Assert.Null(AudioFormat.Parse(WaveFormatExtensible(2, 44100, 8, 1)));
        Assert.Null(AudioFormat.Parse(new byte[10]));
    }

    [Fact]
    public void Mono_uses_front_left_and_right_only()
    {
        // 8-channel float frame (a TV over HDMI): L=0.5, R=0.25, the rest 1.0 (must be ignored).
        var format = new AudioFormat(48000, 8, 32, SampleType.Float32);
        var frame = new byte[32];
        float[] values = [0.5f, 0.25f, 1, 1, 1, 1, 1, 1];
        for (int c = 0; c < 8; c++) BinaryPrimitives.WriteSingleLittleEndian(frame.AsSpan(c * 4), values[c]);
        var mono = new float[1];

        format.ToMono(frame, 1, mono);

        Assert.Equal(0.375f, mono[0], 5);
    }

    [Fact]
    public void Converts_pcm16_and_pcm24()
    {
        var pcm16 = new AudioFormat(48000, 1, 2, SampleType.Int16);
        var mono = new float[1];
        pcm16.ToMono([0x00, 0x40], 1, mono); // 0x4000 = 16384
        Assert.Equal(0.5f, mono[0], 5);

        var pcm24 = new AudioFormat(48000, 1, 3, SampleType.Int24);
        pcm24.ToMono([0x00, 0x00, 0xC0], 1, mono); // 0xC00000 = -4194304
        Assert.Equal(-0.5f, mono[0], 5);
    }
}

public class AccentAndNameTests
{
    private static byte[] Image(params (byte R, byte G, byte B, int Count)[] parts)
    {
        var list = new List<byte>();
        foreach (var (r, g, b, count) in parts)
            for (int i = 0; i < count; i++) list.AddRange([b, g, r, 255]);
        return [.. list];
    }

    [Fact]
    public void Picks_the_dominant_vivid_color_over_grey()
    {
        // Mostly dark grey with a big orange area and a small blue spot.
        var pixels = Image((40, 40, 40, 300), (230, 120, 30, 200), (30, 80, 220, 40));

        var c = Accent.Pick(pixels);

        Assert.NotNull(c);
        Assert.True(c.Value.R > 200 && c.Value.G is > 90 and < 150 && c.Value.B < 60, c.ToString());
    }

    [Fact]
    public void Grey_cover_has_no_accent()
    {
        Assert.Null(Accent.Pick(Image((20, 20, 20, 200), (200, 200, 200, 200), (120, 118, 121, 200))));
    }

    [Fact]
    public void Accent_is_made_readable_on_dark_backgrounds()
    {
        var darkRed = Color.FromRgb(90, 10, 10);

        var c = Accent.ForBackground(darkRed, darkBackground: true);

        var (h, _, l) = Accent.ToHsl(c.R, c.G, c.B);
        Assert.InRange(l, 0.57, 0.75);
        Assert.True(h < 10 || h > 350, $"hue {h}");
    }

    [Theory]
    [InlineData("Spotify.exe", "Spotify")]
    [InlineData("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "ZuneMusic")]
    [InlineData("chrome", "Chrome")]
    [InlineData(@"C:\Program Files\VideoLAN\VLC\vlc.exe", "Vlc")]
    public void Fallback_app_names(string appId, string expected)
    {
        Assert.Equal(expected, MediaService.FallbackAppName(appId));
    }

    [Fact]
    public void Position_is_extrapolated_while_playing()
    {
        var at = new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
        var s = new MediaSnapshot("a", "A", "t", "r", "", null, null, PlaybackState.Playing, true, true, true, true,
            TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(3), at, 1.0);

        Assert.Equal(TimeSpan.FromSeconds(40), s.PositionAt(at.AddSeconds(10)));
        Assert.Equal(TimeSpan.FromMinutes(3), s.PositionAt(at.AddHours(1)));
        Assert.Equal(TimeSpan.FromSeconds(30), (s with { State = PlaybackState.Paused }).PositionAt(at.AddSeconds(10)));
    }
}

public class EndpointNameTests
{
    [Theory]
    // Real names from this machine's MMDevices registry.
    [InlineData("Q70A", "NVIDIA High Definition Audio", "Q70A")]
    [InlineData("Speakers", "Steam Streaming Speakers", "Steam Streaming Speakers")]
    [InlineData("Microphone", "HyperX QuadCast 2", "HyperX QuadCast 2")]
    // Typical Bluetooth and USB headsets.
    [InlineData("Headphones", "AirPods Pro Stereo", "AirPods Pro")]
    [InlineData("Headset", "AirPods Pro Hands-Free AG Audio", "AirPods Pro")]
    [InlineData("Speakers", "Audeze Maxwell", "Audeze Maxwell")]
    [InlineData("Hangszórók", "Realtek(R) Audio", "Realtek(R) Audio")]
    public void Short_names(string desc, string iface, string expected) =>
        Assert.Equal(expected, EndpointNames.Short(desc, iface, $"{desc} ({iface})"));

    [Fact]
    public void Falls_back_to_the_friendly_name()
    {
        Assert.Equal("Speakers (X)", EndpointNames.Short("Speakers", null, "Speakers (X)"));
        Assert.Equal("Speakers", EndpointNames.Short("Speakers", null, null));
        Assert.Equal("?", EndpointNames.Short(null, null, null));
    }

    [Theory]
    [InlineData(9u, EndpointKind.Display)]
    [InlineData(1u, EndpointKind.Speakers)]
    [InlineData(3u, EndpointKind.Headphones)]
    [InlineData(5u, EndpointKind.Headset)]
    [InlineData(4u, EndpointKind.Microphone)]
    [InlineData(10u, EndpointKind.Other)]
    public void Kinds(uint formFactor, EndpointKind kind) => Assert.Equal(kind, EndpointNames.Kind(formFactor));
}
