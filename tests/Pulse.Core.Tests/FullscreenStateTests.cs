namespace Pulse.Core.Tests;

public class FullscreenStateTests
{
    private static readonly (int, int, int, int) Monitor = (0, 0, 2560, 1440);

    [Theory]
    [InlineData(3)] // D3D full-screen game
    [InlineData(4)] // presentation mode
    public void Exclusive_full_screen_and_presentation_mode_count_without_looking_at_the_window(int state)
    {
        Assert.True(FullscreenState.Decide(state, () => throw new InvalidOperationException("not asked")));
    }

    [Fact]
    public void Busy_counts_only_when_the_foreground_window_covers_its_monitor()
    {
        // The shell said "busy" after a click on the desktop; the desktop is not a full-screen app.
        Assert.False(FullscreenState.Decide(2, () => false));
        Assert.True(FullscreenState.Decide(2, () => true));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)] // not present (locked)
    [InlineData(5)] // accepts notifications
    [InlineData(6)] // quiet time
    [InlineData(7)] // a Store app is running (as before: not counted)
    public void Other_states_are_not_full_screen(int state)
    {
        Assert.False(FullscreenState.Decide(state, () => true));
    }

    [Theory]
    [InlineData("Progman")]
    [InlineData("WorkerW")]
    [InlineData("Shell_TrayWnd")]
    [InlineData("Shell_SecondaryTrayWnd")]
    public void The_desktop_and_the_taskbars_are_never_full_screen_apps(string className)
    {
        Assert.True(FullscreenState.IsShellWindow(className));
    }

    [Theory]
    [InlineData("Chrome_WidgetWin_1")]
    [InlineData("UnrealWindow")]
    [InlineData("ApplicationFrameWindow")]
    public void Other_windows_are_judged_by_their_size(string className)
    {
        Assert.False(FullscreenState.IsShellWindow(className));
    }

    [Fact]
    public void A_borderless_full_screen_window_covers_its_monitor()
    {
        Assert.True(FullscreenState.Covers((0, 0, 2560, 1440), Monitor));
        Assert.True(FullscreenState.Covers((-1, -1, 2561, 1441), Monitor));
    }

    [Fact]
    public void A_maximized_window_leaves_the_taskbar_uncovered()
    {
        // Maximized: 8 px of frame beyond the work area, which ends above the 48 px taskbar.
        Assert.False(FullscreenState.Covers((-8, -8, 2568, 1400), Monitor));
    }

    [Fact]
    public void A_window_on_another_monitor_does_not_cover_this_one()
    {
        Assert.False(FullscreenState.Covers((-2559, -1440, 2561, 0), Monitor));
    }
}
