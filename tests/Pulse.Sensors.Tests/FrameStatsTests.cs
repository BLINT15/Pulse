using Pulse.Sensors.Fps;

namespace Pulse.Sensors.Tests;

public sealed class FrameStatsTests
{
    private const long Frequency = 10_000_000; // 100 ns ticks, as QPC usually is

    private static long[] Frames(double fps, double seconds, long start = 0)
    {
        int count = (int)(fps * seconds) + 1;
        return Enumerable.Range(0, count).Select(i => start + (long)(i * Frequency / fps)).ToArray();
    }

    [Fact]
    public void A_steady_rate_gives_its_fps_frame_time_and_low()
    {
        var stamps = Frames(144, 5);
        var r = FrameStats.Compute(stamps, Frequency, stamps[^1] + Frequency / 2)!.Value;

        Assert.Equal(144, r.Fps, 0);
        Assert.Equal(1000.0 / 144, r.FrameTimeMs, 1);
        Assert.Equal(144, r.OnePercentLow!.Value, 0);
    }

    [Fact]
    public void Stutters_pull_the_one_percent_low_down_but_not_the_average_much()
    {
        // 60 fps for 10 s, with one 100 ms hitch every second.
        var stamps = new List<long>();
        long t = 0;
        for (int i = 0; i < 600; i++)
        {
            stamps.Add(t);
            t += i % 60 == 59 ? Frequency / 10 : Frequency / 60;
        }
        var r = FrameStats.Compute(stamps.ToArray(), Frequency, stamps[^1])!.Value;

        Assert.InRange(r.Fps, 50, 60);
        Assert.InRange(r.OnePercentLow!.Value, 9, 20);
    }

    [Fact]
    public void Too_few_frames_give_no_low_and_stale_frames_give_nothing()
    {
        var stamps = Frames(30, 2);  // 60 intervals
        var r = FrameStats.Compute(stamps, Frequency, stamps[^1])!.Value;
        Assert.Equal(30, r.Fps, 0);
        Assert.Null(r.OnePercentLow);

        Assert.Null(FrameStats.Compute(stamps, Frequency, stamps[^1] + 4 * Frequency));
        Assert.Null(FrameStats.Compute(stamps.AsSpan(0, 1), Frequency, stamps[0]));
    }

    [Fact]
    public void Percentile_interpolates_between_ranks()
    {
        double[] sorted = [1, 2, 3, 4, 5];
        Assert.Equal(3, FrameStats.Percentile(sorted, 0.5));
        Assert.Equal(4.96, FrameStats.Percentile(sorted, 0.99), 6);
        Assert.Equal(5, FrameStats.Percentile(sorted, 1));
        Assert.Equal(0, FrameStats.Percentile([], 0.5));
    }
}
