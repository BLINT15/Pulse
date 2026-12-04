using Pulse.Core.Pomodoro;
using Pulse.Core.Settings;

namespace Pulse.Core.Tests;

public sealed class PomodoroTests
{
    private TimeSpan _now = TimeSpan.FromHours(1);
    private DateOnly _today = new(2026, 12, 4);

    private PomodoroTimer Timer(PomodoroSettings? settings = null) =>
        new(settings ?? new PomodoroSettings(), () => _now, () => _today);

    private void Wait(double minutes) => _now += TimeSpan.FromMinutes(minutes);

    [Fact]
    public void Idle_shows_a_full_focus_period_and_does_not_count_down()
    {
        var t = Timer();
        Wait(5);
        var s = t.State;
        Assert.Equal(PomodoroPhase.Idle, s.Phase);
        Assert.False(s.Running);
        Assert.Equal("25:00", s.Clock);
        Assert.Null(t.Tick());
    }

    [Fact]
    public void Counts_down_pauses_and_resumes()
    {
        var t = Timer();
        t.Start();
        Wait(10.5);
        Assert.Equal("14:30", t.State.Clock);
        t.Pause();
        Wait(60);
        Assert.Equal("14:30", t.State.Clock);
        Assert.False(t.State.Running);
        t.Toggle();
        Wait(0.5);
        Assert.Equal("14:00", t.State.Clock);
        Assert.Equal(0.44, t.State.Progress, 2);
    }

    [Fact]
    public void Clock_rounds_up_like_a_countdown()
    {
        var t = Timer();
        t.Start();
        _now += TimeSpan.FromMilliseconds(400);
        Assert.Equal("25:00", t.State.Clock);
        _now += TimeSpan.FromMilliseconds(700);
        Assert.Equal("24:59", t.State.Clock);
    }

    [Fact]
    public void Focus_then_short_breaks_then_a_long_break_after_four()
    {
        var t = Timer();
        t.Start();
        var phases = new List<PomodoroPhase>();
        for (int i = 0; i < 8; i++)
        {
            Wait(t.State.Remaining.TotalMinutes);
            var transition = t.Tick();
            Assert.NotNull(transition);
            Assert.True(transition.Completed);
            phases.Add(transition.Next);
            if (!t.State.Running) t.Start(); // focus waits for a click by default
        }

        Assert.Equal(
            [PomodoroPhase.ShortBreak, PomodoroPhase.Focus, PomodoroPhase.ShortBreak, PomodoroPhase.Focus,
             PomodoroPhase.ShortBreak, PomodoroPhase.Focus, PomodoroPhase.LongBreak, PomodoroPhase.Focus],
            phases);
        Assert.Equal(4, t.State.CompletedToday);
        Assert.Equal(0, t.State.FocusInCycle);
    }

    [Fact]
    public void Breaks_start_by_themselves_and_focus_waits_by_default()
    {
        var t = Timer();
        t.Start();
        Wait(25);
        var toBreak = t.Tick()!;
        Assert.Equal(PomodoroPhase.ShortBreak, toBreak.Next);
        Assert.True(toBreak.NextRunning);
        Assert.True(t.State.Running);
        Assert.Equal("05:00", t.State.Clock);

        Wait(5);
        var toFocus = t.Tick()!;
        Assert.Equal(PomodoroPhase.Focus, toFocus.Next);
        Assert.False(toFocus.NextRunning);
        Wait(3);
        Assert.Equal("25:00", t.State.Clock); // waiting, not counting
    }

    [Fact]
    public void Skipping_moves_on_without_counting_and_reset_starts_over()
    {
        var t = Timer();
        t.Start();
        Wait(3);
        var skipped = t.Skip()!;
        Assert.False(skipped.Completed);
        Assert.Equal(PomodoroPhase.ShortBreak, skipped.Next);
        Assert.Equal(0, t.State.CompletedToday);
        Assert.Equal(1, t.State.FocusInCycle);

        t.Reset();
        Assert.Equal(PomodoroPhase.Idle, t.State.Phase);
        Assert.Equal(0, t.State.FocusInCycle);
        Assert.Null(t.Skip());
    }

    [Fact]
    public void A_late_tick_starts_the_next_phase_from_now()
    {
        var t = Timer();
        t.Start();
        Wait(40); // the machine slept through the end
        t.Tick();
        Assert.Equal(PomodoroPhase.ShortBreak, t.State.Phase);
        Assert.Equal("05:00", t.State.Clock);
    }

    [Fact]
    public void Completed_count_restarts_the_next_day()
    {
        var t = Timer();
        t.Start();
        Wait(25);
        t.Tick();
        Assert.Equal(1, t.State.CompletedToday);
        _today = _today.AddDays(1);
        Assert.Equal(0, t.State.CompletedToday);
    }

    [Fact]
    public void New_durations_show_at_once_when_idle()
    {
        var t = Timer();
        t.Configure(new PomodoroSettings { FocusMinutes = 50 });
        Assert.Equal("50:00", t.State.Clock);
    }

    [Fact]
    public void Settings_are_clamped()
    {
        var p = new PomodoroSettings { FocusMinutes = 0, ShortBreakMinutes = 500, LongBreakEvery = 1 }.Normalized();
        Assert.Equal(25, p.FocusMinutes);
        Assert.Equal(60, p.ShortBreakMinutes);
        Assert.Equal(2, p.LongBreakEvery);
    }
}
