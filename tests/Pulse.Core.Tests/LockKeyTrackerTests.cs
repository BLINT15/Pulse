using Pulse.Core.Input;

namespace Pulse.Core.Tests;

public class LockKeyTrackerTests
{
    private readonly LockKeyTracker _tracker = new();

    [Fact]
    public void A_press_is_reported_once_on_key_down()
    {
        Assert.Equal(LockKey.CapsLock, _tracker.OnKey(LockKeys.VK_CAPITAL, isUp: false, nowMs: 1000));
        Assert.Null(_tracker.OnKey(LockKeys.VK_CAPITAL, isUp: true, nowMs: 1080));
    }

    [Fact]
    public void Auto_repeat_while_held_is_not_a_new_press()
    {
        Assert.NotNull(_tracker.OnKey(LockKeys.VK_NUMLOCK, false, 1000));
        // Initial repeat delay, then ~30 ms repeats.
        for (long t = 1500; t < 3000; t += 33)
            Assert.Null(_tracker.OnKey(LockKeys.VK_NUMLOCK, false, t));
        Assert.Null(_tracker.OnKey(LockKeys.VK_NUMLOCK, true, 3010));
    }

    [Fact]
    public void Quick_double_press_counts_twice()
    {
        Assert.NotNull(_tracker.OnKey(LockKeys.VK_CAPITAL, false, 1000));
        Assert.Null(_tracker.OnKey(LockKeys.VK_CAPITAL, true, 1060));
        Assert.NotNull(_tracker.OnKey(LockKeys.VK_CAPITAL, false, 1120));
    }

    [Fact]
    public void A_lost_key_up_does_not_swallow_the_next_press()
    {
        Assert.NotNull(_tracker.OnKey(LockKeys.VK_CAPITAL, false, 1000));
        // The key-up went to the secure desktop; the user presses again 5 s later.
        Assert.Equal(LockKey.CapsLock, _tracker.OnKey(LockKeys.VK_CAPITAL, false, 6000));
    }

    [Fact]
    public void Keys_are_tracked_independently()
    {
        Assert.Equal(LockKey.CapsLock, _tracker.OnKey(LockKeys.VK_CAPITAL, false, 1000));
        Assert.Equal(LockKey.ScrollLock, _tracker.OnKey(LockKeys.VK_SCROLL, false, 1010));
        Assert.Equal(LockKey.Insert, _tracker.OnKey(LockKeys.VK_INSERT, false, 1020));
    }

    [Theory]
    [InlineData(0x41)] // A
    [InlineData(0x10)] // Shift
    [InlineData(0x13)] // Pause
    public void Other_keys_are_ignored(int vk)
    {
        Assert.Null(_tracker.OnKey(vk, false, 1000));
        Assert.Null(_tracker.OnKey(vk, true, 1050));
    }

    [Fact]
    public void Virtual_keys_and_names_round_trip()
    {
        foreach (var key in LockKeys.All)
        {
            Assert.Equal(key, LockKeys.FromVirtualKey(LockKeys.VirtualKey(key)));
            Assert.False(string.IsNullOrWhiteSpace(LockKeys.DisplayName(key)));
        }
    }
}
