using Pulse.Core.Settings;
using Pulse.Core.Timers;

namespace Pulse.Core.Tests;

public sealed class TimerTests
{
    private TimeSpan _now = TimeSpan.FromHours(1);

    private void Wait(double seconds) => _now += TimeSpan.FromSeconds(seconds);

    [Fact]
    public void Stopwatch_counts_up_pauses_and_resumes()
    {
        var w = new StopwatchClock(() => _now);
        Assert.True(w.State.IsIdle);
        Wait(30);
        Assert.Equal(TimeSpan.Zero, w.Elapsed);

        w.Start();
        Wait(12.34);
        Assert.Equal("00:12", TimeText.Elapsed(w.Elapsed));
        Assert.Equal("00:12.3", TimeText.ElapsedTenths(w.Elapsed));
        w.Pause();
        Wait(100);
        Assert.Equal(12.34, w.Elapsed.TotalSeconds, 3);
        w.Toggle();
        Wait(3600);
        Assert.Equal("1:00:12", TimeText.Elapsed(w.Elapsed));
        Assert.False(w.State.IsIdle);

        w.Reset();
        Assert.True(w.State.IsIdle);
        Assert.False(w.Running);
    }

    [Fact]
    public void Laps_are_recorded_only_while_running()
    {
        var w = new StopwatchClock(() => _now);
        Assert.False(w.Lap());
        w.Start();
        Wait(10);
        Assert.True(w.Lap());
        Wait(15);
        Assert.True(w.Lap());

        var s = w.State;
        Assert.Equal([TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(25)], s.Laps);
        Assert.Equal(TimeSpan.FromSeconds(15), s.LapLength(1));
        w.Pause();
        Assert.False(w.Lap());
        w.Reset();
        Assert.Empty(w.State.Laps);
    }

    [Fact]
    public void Timer_counts_down_and_finishes()
    {
        var t = new TimerClock(() => _now, TimeSpan.FromMinutes(5));
        Assert.True(t.State.IsIdle);
        Assert.Equal("05:00", TimeText.Remaining(t.State.Remaining));

        t.Start();
        Wait(0.4);
        Assert.Equal("05:00", TimeText.Remaining(t.State.Remaining)); // rounded up like a countdown
        Wait(150);
        Assert.Equal("02:30", TimeText.Remaining(t.State.Remaining));
        Assert.Equal(0.5, t.State.Progress, 2);
        Assert.False(t.Tick());

        Wait(150);
        Assert.True(t.Tick());
        var s = t.State;
        Assert.True(s.Finished);
        Assert.False(s.Running);
        Assert.Equal(TimeSpan.Zero, s.Remaining);
        Assert.False(t.Tick()); // once
    }

    [Fact]
    public void A_finished_timer_starts_over_or_snoozes()
    {
        var t = new TimerClock(() => _now, TimeSpan.FromMinutes(1));
        t.Start();
        Wait(61);
        Assert.True(t.Tick());

        t.Start(); // again, the full minute
        Assert.Equal(TimeSpan.FromMinutes(1), t.State.Remaining);
        Wait(60);
        Assert.True(t.Tick());

        t.Add(TimeSpan.FromMinutes(1)); // a minute more after it ran out: runs for that minute
        Assert.True(t.State.Running);
        Assert.Equal(TimeSpan.FromMinutes(1), t.State.Length);
    }

    [Fact]
    public void Adding_time_extends_a_running_or_paused_timer()
    {
        var t = new TimerClock(() => _now, TimeSpan.FromMinutes(2));
        t.Start();
        Wait(30);
        t.Add(TimeSpan.FromMinutes(1));
        Assert.Equal(TimeSpan.FromMinutes(3), t.State.Length);
        Assert.Equal(TimeSpan.FromSeconds(150), t.State.Remaining);
        t.Pause();
        t.Add(TimeSpan.FromMinutes(1));
        Assert.Equal(TimeSpan.FromSeconds(210), t.State.Remaining);

        t.Reset();
        Assert.True(t.State.IsIdle);
        Assert.Equal(TimeSpan.FromMinutes(4), t.State.Remaining);
    }

    [Fact]
    public void Timer_length_is_kept_in_range()
    {
        var t = new TimerClock(() => _now, TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromSeconds(TimerSettings.DefaultSeconds), t.State.Length);
        t.Set(TimeSpan.FromDays(3));
        Assert.Equal(TimerClock.MaxLength, t.State.Length);
        t.Add(TimeSpan.FromHours(1));
        Assert.Equal(TimerClock.MaxLength, t.State.Length);
    }

    [Theory]
    [InlineData("5", 300)]
    [InlineData("2.5", 150)]
    [InlineData("7:30", 450)]
    [InlineData("1:05:00", 3900)]
    [InlineData("90s", 90)]
    [InlineData("90 mp", 90)]
    [InlineData("1h 30m", 5400)]
    [InlineData("1 óra 5 perc", 3900)]
    [InlineData(" 10 ", 600)]
    public void Typed_lengths_are_understood(string text, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), TimeText.ParseLength(text));

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("7:75")]
    [InlineData("5 napot")]
    [InlineData("25:00:00")]
    public void Nonsense_lengths_are_refused(string text) => Assert.Null(TimeText.ParseLength(text));

    [Theory]
    [InlineData(300, "5 perc")]
    [InlineData(450, "7 perc 30 mp")]
    [InlineData(5400, "1 óra 30 perc")]
    [InlineData(45, "45 mp")]
    public void Lengths_read_in_words(int seconds, string text) => Assert.Equal(text, TimeText.Length(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void The_taskbar_shows_the_clock_in_use()
    {
        var idle = new StopwatchState(false, TimeSpan.Zero, []);
        var counting = new StopwatchState(true, TimeSpan.FromSeconds(5), []);
        var set = new TimerState(false, false, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
        var running = new TimerState(true, false, TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5));

        Assert.Equal(TimerMode.Stopwatch, new TimerSnapshot(TimerMode.Stopwatch, idle, set).Shown);
        Assert.Equal(TimerMode.Timer, new TimerSnapshot(TimerMode.Stopwatch, idle, running).Shown);
        Assert.Equal(TimerMode.Stopwatch, new TimerSnapshot(TimerMode.Timer, counting, set).Shown);
        Assert.Equal(TimerMode.Timer, new TimerSnapshot(TimerMode.Timer, counting, running).Shown); // both busy: the picked one
    }

    [Fact]
    public void The_service_reports_choices_and_ticks()
    {
        using var service = new TimerService(new TimerSettings { Seconds = 1 });
        var chosen = new List<(TimerMode, TimeSpan)>();
        var finished = new ManualResetEventSlim();
        service.Chosen += (m, l) => chosen.Add((m, l));
        service.Finished += _ => finished.Set();

        service.SetMode(TimerMode.Stopwatch);
        service.SetTimer(TimeSpan.FromSeconds(1), start: true);
        Assert.Equal([(TimerMode.Stopwatch, TimeSpan.FromSeconds(1)), (TimerMode.Timer, TimeSpan.FromSeconds(1))], chosen);
        Assert.True(service.State.Timer.Running);

        Assert.True(finished.Wait(TimeSpan.FromSeconds(5)), "the timer did not run out");
        Assert.True(service.State.Timer.Finished);

        // Settings with a new length do not disturb a timer in use, and set one that is not.
        service.Configure(new TimerSettings { Mode = TimerMode.Timer, Seconds = 600 });
        Assert.True(service.State.Timer.Finished);
        service.ResetTimer();
        service.Configure(new TimerSettings { Mode = TimerMode.Timer, Seconds = 600 });
        Assert.Equal(TimeSpan.FromMinutes(10), service.State.Timer.Length);
    }
}
