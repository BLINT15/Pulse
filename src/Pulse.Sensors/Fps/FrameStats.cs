namespace Pulse.Sensors.Fps;

/// <summary>Frame rate of one process: average over the last couple of seconds, and the 1% low.</summary>
/// <param name="Api">Which events counted the frames: "DXGI" (Direct3D 10-12), "D3D9", or "DxgKrnl" (Vulkan, OpenGL, other).</param>
public sealed record FrameRateReading(
    int ProcessId,
    string ProcessName,
    double Fps,
    double FrameTimeMs,
    double? OnePercentLowFps,
    string Api);

/// <summary>Pure frame-time arithmetic on present time stamps (QueryPerformanceCounter ticks).</summary>
public static class FrameStats
{
    /// <summary>The average is taken over this much of the newest frames.</summary>
    public static readonly TimeSpan AverageWindow = TimeSpan.FromSeconds(2);

    /// <summary>No frame for this long: the app stopped presenting (paused, minimized), so no reading.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(3);

    /// <summary>The 1% low needs at least this many frame times.</summary>
    public const int MinFramesForLow = 100;

    /// <param name="stamps">Present time stamps, oldest first.</param>
    /// <param name="now">The current QPC time: stamps arrive up to a second late (ETW buffering).</param>
    /// <returns>(fps, frame time ms, 1% low fps), or null without enough recent frames.</returns>
    public static (double Fps, double FrameTimeMs, double? OnePercentLow)? Compute(ReadOnlySpan<long> stamps, long frequency, long now)
    {
        if (stamps.Length < 2 || frequency <= 0) return null;
        long last = stamps[^1];
        if (now - last > StaleAfter.TotalSeconds * frequency) return null;

        // Average: frames within the window that ends at the newest stamp.
        long windowStart = last - (long)(AverageWindow.TotalSeconds * frequency);
        int first = stamps.Length - 1;
        while (first > 0 && stamps[first - 1] >= windowStart) first--;
        int intervals = stamps.Length - 1 - first;
        if (intervals < 1) return null;
        double seconds = (double)(last - stamps[first]) / frequency;
        if (seconds <= 0) return null;
        double fps = intervals / seconds;

        // 1% low: the frame time 99% of frames beat, over everything we keep (about 10 s).
        double? low = null;
        if (stamps.Length - 1 >= MinFramesForLow)
        {
            var deltas = new double[stamps.Length - 1];
            for (int i = 1; i < stamps.Length; i++) deltas[i - 1] = (double)(stamps[i] - stamps[i - 1]) / frequency;
            Array.Sort(deltas);
            double p99 = Percentile(deltas, 0.99);
            if (p99 > 0) low = 1 / p99;
        }
        return (fps, 1000 / fps, low);
    }

    /// <summary>Linear interpolation between the closest ranks (h = p·(N−1)), as PresentMon does.</summary>
    public static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0) return 0;
        double h = p * (sorted.Length - 1);
        int lo = (int)Math.Floor(h);
        int hi = Math.Min(lo + 1, sorted.Length - 1);
        return sorted[lo] + (h - lo) * (sorted[hi] - sorted[lo]);
    }
}
