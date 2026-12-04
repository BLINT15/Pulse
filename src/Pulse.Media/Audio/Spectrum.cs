namespace Pulse.Media.Audio;

/// <summary>Fixed-size ring of the most recent mono samples. Single-threaded (visualizer thread).</summary>
internal sealed class SampleRing
{
    private readonly float[] _buffer;
    private int _next;

    public SampleRing(int capacity) => _buffer = new float[capacity];

    public void Write(ReadOnlySpan<float> samples)
    {
        if (samples.Length >= _buffer.Length) samples = samples[^_buffer.Length..];
        int first = Math.Min(samples.Length, _buffer.Length - _next);
        samples[..first].CopyTo(_buffer.AsSpan(_next));
        samples[first..].CopyTo(_buffer);
        _next = (_next + samples.Length) % _buffer.Length;
    }

    public void WriteSilence(int count)
    {
        count = Math.Min(count, _buffer.Length);
        int first = Math.Min(count, _buffer.Length - _next);
        _buffer.AsSpan(_next, first).Clear();
        _buffer.AsSpan(0, count - first).Clear();
        _next = (_next + count) % _buffer.Length;
    }

    /// <summary>Copies the latest <c>dest.Length</c> samples, oldest first.</summary>
    public void CopyLatest(Span<float> dest)
    {
        int n = Math.Min(dest.Length, _buffer.Length);
        int start = (_next - n + _buffer.Length) % _buffer.Length;
        int first = Math.Min(n, _buffer.Length - start);
        _buffer.AsSpan(start, first).CopyTo(dest);
        _buffer.AsSpan(0, n - first).CopyTo(dest[first..]);
    }
}

/// <summary>In-place iterative radix-2 FFT with precomputed twiddles and bit reversal.</summary>
internal sealed class Fft
{
    private readonly int _n;
    private readonly int[] _reverse;
    private readonly float[] _cos;
    private readonly float[] _sin;

    public Fft(int n)
    {
        if (n < 2 || (n & (n - 1)) != 0) throw new ArgumentException("FFT size must be a power of two", nameof(n));
        _n = n;
        int bits = (int)Math.Log2(n);
        _reverse = new int[n];
        for (int i = 0; i < n; i++)
        {
            int r = 0;
            for (int b = 0; b < bits; b++) r |= ((i >> b) & 1) << (bits - 1 - b);
            _reverse[i] = r;
        }
        _cos = new float[n / 2];
        _sin = new float[n / 2];
        for (int i = 0; i < n / 2; i++)
        {
            _cos[i] = (float)Math.Cos(-2 * Math.PI * i / n);
            _sin[i] = (float)Math.Sin(-2 * Math.PI * i / n);
        }
    }

    public int Size => _n;

    public void Transform(Span<float> re, Span<float> im)
    {
        for (int i = 0; i < _n; i++)
        {
            int j = _reverse[i];
            if (j > i)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        for (int size = 2; size <= _n; size <<= 1)
        {
            int half = size >> 1;
            int step = _n / size;
            for (int start = 0; start < _n; start += size)
            {
                for (int k = 0; k < half; k++)
                {
                    float wr = _cos[k * step], wi = _sin[k * step];
                    int a = start + k, b = a + half;
                    float tr = re[b] * wr - im[b] * wi;
                    float ti = re[b] * wi + im[b] * wr;
                    re[b] = re[a] - tr;
                    im[b] = im[a] - ti;
                    re[a] += tr;
                    im[a] += ti;
                }
            }
        }
    }
}

/// <summary>
/// Turns the latest samples into <c>bands</c> bar heights in [0, 1]: Hann window, FFT,
/// log-spaced bands, a gentle treble tilt (music is quieter up high), automatic gain so the
/// bars move at any volume, and fast-attack / slow-release smoothing.
/// </summary>
internal sealed class SpectrumAnalyzer
{
    public const double RangeDb = 42;
    private const double FloorDb = -48;      // auto gain never amplifies below this (noise)
    private const double GainReleaseDb = 0.12; // per frame, ~3.6 dB/s at 30 fps
    private const double TiltDbPerOctave = 3;
    private const float Attack = 0.65f;
    private const float Release = 0.86f;
    private const float SilenceRms = 1e-4f;

    private readonly Fft _fft;
    private readonly float[] _window;
    private readonly float[] _samples;
    private readonly float[] _re;
    private readonly float[] _im;
    private readonly double _minHz;
    private readonly double _maxHz;
    private (int From, int To, double TiltDb)[] _bins = [];
    private double _reference = FloorDb;

    public SpectrumAnalyzer(int bands, int fftSize = 2048, double minHz = 50, double maxHz = 15000)
    {
        Bands = bands;
        _fft = new Fft(fftSize);
        _window = new float[fftSize];
        for (int i = 0; i < fftSize; i++) _window[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (fftSize - 1)));
        _samples = new float[fftSize];
        _re = new float[fftSize];
        _im = new float[fftSize];
        _minHz = minHz;
        _maxHz = maxHz;
    }

    public int Bands { get; }

    public int FftSize => _fft.Size;

    public int SampleRate { get; private set; }

    /// <summary>The FFT bins [From, To) of each band; recomputed when the sample rate changes.</summary>
    public IReadOnlyList<(int From, int To, double TiltDb)> BandBins => _bins;

    public void SetSampleRate(int sampleRate)
    {
        if (sampleRate == SampleRate) return;
        SampleRate = sampleRate;
        double binHz = (double)sampleRate / _fft.Size;
        double maxHz = Math.Min(_maxHz, sampleRate / 2.0 * 0.95);
        var bins = new (int, int, double)[Bands];
        int previousTo = 1; // skip DC
        for (int b = 0; b < Bands; b++)
        {
            double lo = _minHz * Math.Pow(maxHz / _minHz, (double)b / Bands);
            double hi = _minHz * Math.Pow(maxHz / _minHz, (double)(b + 1) / Bands);
            int from = Math.Max(previousTo, (int)Math.Floor(lo / binHz));
            int to = Math.Max(from + 1, (int)Math.Ceiling(hi / binHz));
            to = Math.Min(to, _fft.Size / 2);
            from = Math.Min(from, to - 1);
            double center = Math.Sqrt(lo * hi);
            bins[b] = (from, to, TiltDbPerOctave * Math.Log2(center / 1000));
            previousTo = to;
        }
        _bins = bins;
    }

    /// <summary>
    /// Updates <paramref name="levels"/> (smoothed bar heights, one per band) from the latest
    /// samples. Returns false when everything has decayed to zero.
    /// </summary>
    public bool Process(SampleRing ring, Span<float> levels)
    {
        ring.CopyLatest(_samples);
        double energy = 0;
        for (int i = 0; i < _samples.Length; i++)
        {
            float s = _samples[i];
            energy += s * s;
            _re[i] = s * _window[i];
            _im[i] = 0;
        }
        bool silent = Math.Sqrt(energy / _samples.Length) < SilenceRms;

        Span<double> db = stackalloc double[Bands];
        double loudest = double.NegativeInfinity;
        if (!silent)
        {
            _fft.Transform(_re, _im);
            double norm = 4.0 / _fft.Size; // Hann: a full-scale sine peaks at N/4
            for (int b = 0; b < Bands; b++)
            {
                var (from, to, tilt) = _bins[b];
                double peak = 0;
                for (int k = from; k < to; k++)
                {
                    double mag = (_re[k] * _re[k] + _im[k] * _im[k]);
                    if (mag > peak) peak = mag;
                }
                db[b] = 10 * Math.Log10(Math.Max(peak * norm * norm, 1e-12)) + tilt;
                loudest = Math.Max(loudest, db[b]);
            }
            _reference = Math.Max(loudest, Math.Max(FloorDb, _reference - GainReleaseDb));
        }

        bool any = false;
        for (int b = 0; b < Bands; b++)
        {
            float target = silent ? 0f : (float)Math.Clamp((db[b] - (_reference - RangeDb)) / RangeDb, 0, 1);
            float level = levels[b];
            level = target > level ? level + (target - level) * Attack : Math.Max(target, level * Release);
            if (level < 0.004f) level = 0;
            levels[b] = level;
            any |= level > 0;
        }
        return any;
    }
}

/// <summary>Retry delays after capture failures: 250 ms doubling up to 15 s.</summary>
internal static class Backoff
{
    public static TimeSpan Delay(int failures) => failures <= 0
        ? TimeSpan.Zero
        : TimeSpan.FromMilliseconds(Math.Min(15_000, 250 * Math.Pow(2, Math.Min(failures - 1, 10))));
}
