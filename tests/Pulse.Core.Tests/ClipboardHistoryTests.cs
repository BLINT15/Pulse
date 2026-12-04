using Pulse.Core.Clipboard;

namespace Pulse.Core.Tests;

public sealed class ClipboardHistoryTests
{
    private static readonly DateTime T0 = new(2026, 12, 4, 13, 0, 0);

    [Fact]
    public void Newest_first_duplicates_move_up_and_the_oldest_fall_off()
    {
        var h = new ClipboardHistory(3);
        h.Add("a", T0);
        h.Add("b", T0);
        h.Add("c", T0);
        h.Add("a", T0);
        Assert.Equal(["a", "c", "b"], h.Items.Select(i => i.Text));
        h.Add("d", T0);
        Assert.Equal(["d", "a", "c"], h.Items.Select(i => i.Text));
    }

    [Fact]
    public void Empty_too_long_and_paused_copies_are_not_kept()
    {
        var h = new ClipboardHistory(10);
        Assert.False(h.Add("   \r\n", T0));
        Assert.False(h.Add(new string('x', ClipboardHistory.MaxTextLength + 1), T0));
        h.Paused = true;
        Assert.False(h.Add("secret", T0));
        h.Paused = false;
        Assert.True(h.Add("ok", T0));
        Assert.Single(h.Items);
    }

    [Fact]
    public void Remove_clear_and_a_smaller_capacity()
    {
        var h = new ClipboardHistory(5);
        foreach (var t in new[] { "1", "2", "3", "4" }) h.Add(t, T0);
        h.Remove(h.Items[1].Id); // "3"
        Assert.Equal(["4", "2", "1"], h.Items.Select(i => i.Text));
        h.Capacity = 2;
        Assert.Equal(["4", "2"], h.Items.Select(i => i.Text));
        h.Clear();
        Assert.Empty(h.Items);
    }

    [Fact]
    public void Changed_reports_the_new_list()
    {
        var h = new ClipboardHistory(5);
        IReadOnlyList<ClipboardEntry>? seen = null;
        h.Changed += items => seen = items;
        h.Add("x", T0);
        Assert.Equal("x", Assert.Single(seen!).Text);
    }

    [Fact]
    public void Preview_collapses_whitespace_and_cuts_long_texts()
    {
        var entry = new ClipboardEntry(1, "  first line\r\n\tsecond   line  ", T0);
        Assert.Equal("first line second line", entry.Preview());
        var longOne = new ClipboardEntry(2, new string('y', 500), T0);
        Assert.Equal(161, longOne.Preview(160).Length);
        Assert.EndsWith("…", longOne.Preview(160));
    }
}
