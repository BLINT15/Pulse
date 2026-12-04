using Pulse.Core.Input;
using Pulse.Core.Settings;

namespace Pulse.Core.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pulse-settings-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_dir, "settings.json");

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* temp */ }
    }

    [Fact]
    public void First_run_uses_defaults_and_writes_nothing_until_a_change()
    {
        var store = new SettingsStore(FilePath);

        Assert.Equal("defaults", store.LoadedFrom);
        Assert.Equal(PulseSettings.Default, store.Current);
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void Changes_are_saved_and_read_back()
    {
        var store = new SettingsStore(FilePath);
        store.Update(s => s with
        {
            SensorIntervalSeconds = 2,
            MediaWidget = s.MediaWidget with { Side = WidgetSide.Right },
            DisabledMonitors = ["DISPLAY2"],
            Audio = s.Audio with { MicMuteHotkey = "Ctrl+Shift+F12", HiddenOutputs = ["{0.0.0.00000000}.{abc}"] },
        });

        var reloaded = new SettingsStore(FilePath);

        Assert.Equal("file", reloaded.LoadedFrom);
        Assert.Equal(2, reloaded.Current.SensorIntervalSeconds);
        Assert.Equal(WidgetSide.Right, reloaded.Current.MediaWidget.Side);
        Assert.Equal(["DISPLAY2"], reloaded.Current.DisabledMonitors);
        Assert.Equal("Ctrl+Shift+F12", reloaded.Current.Audio.MicMuteHotkey);
        Assert.Single(reloaded.Current.Audio.HiddenOutputs);
    }

    [Fact]
    public void Second_save_keeps_the_previous_file_as_backup()
    {
        var store = new SettingsStore(FilePath);
        store.Update(s => s with { SensorIntervalSeconds = 2 });
        store.Update(s => s with { SensorIntervalSeconds = 5 });

        Assert.True(File.Exists(FilePath + ".bak"));
        Assert.Equal(2, SettingsStore.Deserialize(File.ReadAllText(FilePath + ".bak")).SensorIntervalSeconds);
        Assert.False(File.Exists(FilePath + ".tmp"));
    }

    [Fact]
    public void A_damaged_file_falls_back_to_the_backup_and_is_set_aside()
    {
        var store = new SettingsStore(FilePath);
        store.Update(s => s with { SensorIntervalSeconds = 2 });
        store.Update(s => s with { SensorIntervalSeconds = 5 });
        File.WriteAllText(FilePath, "{ this is not json");

        var reloaded = new SettingsStore(FilePath);

        Assert.Equal("backup", reloaded.LoadedFrom);
        Assert.Equal(2, reloaded.Current.SensorIntervalSeconds);
        Assert.Single(Directory.GetFiles(_dir, "settings.json.damaged-*"));
    }

    [Fact]
    public void Missing_and_unknown_properties_are_tolerated()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, """
            {
              // written by an older or newer Pulse
              "version": 1,
              "visualizer": false,
              "somethingFromTheFuture": { "x": 1 },
              "lockKeys": { "insert": false },
            }
            """);

        var s = new SettingsStore(FilePath).Current;

        Assert.False(s.Visualizer);
        Assert.False(s.LockKeys.Insert);
        Assert.True(s.LockKeys.CapsLock);              // default kept
        Assert.Equal(2000, s.LockKeys.DurationMs);      // default kept
        Assert.Equal(WidgetSide.Left, s.MediaWidget.Side);
    }

    [Fact]
    public void Out_of_range_values_are_clamped()
    {
        var s = SettingsStore.Deserialize("""{ "sensorIntervalSeconds": 7, "cpuMetric": "bogus", "lockKeys": { "durationMs": 50 } }""");

        Assert.Equal(5, s.SensorIntervalSeconds);
        Assert.Equal("utility", s.CpuMetric);
        Assert.Equal(500, s.LockKeys.DurationMs);
    }

    [Fact]
    public void No_op_update_does_not_notify()
    {
        var store = new SettingsStore(FilePath);
        int calls = 0;
        store.Changed += (_, _) => calls++;

        store.Update(s => s with { });
        store.Update(s => s with { Visualizer = false });

        Assert.Equal(1, calls);
    }

    [Fact]
    public void Taskbar_relevant_changes_are_detected()
    {
        var a = PulseSettings.Default;

        Assert.False(a.AffectsTaskbar(a with { SensorIntervalSeconds = 2 }));
        Assert.True(a.AffectsTaskbar(a with { DisabledMonitors = ["DISPLAY3"] }));
        Assert.True(a.AffectsTaskbar(a with { AudioWidget = a.AudioWidget with { Enabled = false } }));
    }
}

public class HotkeyTests
{
    [Theory]
    [InlineData("Ctrl+Alt+M", HotkeyModifiers.Ctrl | HotkeyModifiers.Alt, 0x4D)]
    [InlineData("shift + win + f13", HotkeyModifiers.Shift | HotkeyModifiers.Win, 0x7C)]
    [InlineData("Ctrl+NumPad0", HotkeyModifiers.Ctrl, 0x60)]
    [InlineData("F20", HotkeyModifiers.None, 0x83)]
    [InlineData("Pause", HotkeyModifiers.None, 0x13)]
    public void Parses(string text, HotkeyModifiers mods, int vk)
    {
        Assert.True(Hotkey.TryParse(text, out var hotkey));
        Assert.Equal(new Hotkey(mods, vk), hotkey);
    }

    [Theory]
    [InlineData("")]
    [InlineData("M")]            // plain letter: would swallow normal typing
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Ctrl+Nope")]
    [InlineData("Ctrl+F25")]
    public void Rejects(string text) => Assert.False(Hotkey.TryParse(text, out _));

    [Theory]
    [InlineData("Ctrl+Alt+M")]
    [InlineData("Ctrl+Shift+F12")]
    [InlineData("Alt+Win+PageDown")]
    public void Round_trips(string text)
    {
        Assert.True(Hotkey.TryParse(text, out var hotkey));
        Assert.Equal(text, hotkey.ToString());
    }

    [Theory]
    [InlineData("Ctrl+Shift+M")]      // no AltGr in it
    [InlineData("Ctrl+Win+Alt+M")]    // Win+Ctrl+Alt is not AltGr
    [InlineData("Alt+F4")]
    public void Only_ctrl_alt_can_type_an_altgr_character(string text)
    {
        Assert.True(Hotkey.TryParse(text, out var hotkey));
        Assert.Null(KeyboardLayouts.AltGrCharacter(hotkey!.Value));
    }

    [Fact]
    public void Layout_check_runs_for_ctrl_alt()
    {
        // Calls into user32 for real; what it finds depends on the installed layouts.
        Assert.True(Hotkey.TryParse("Ctrl+Alt+M", out var hotkey));
        var typed = KeyboardLayouts.AltGrCharacter(hotkey!.Value);
        Assert.True(typed is null || typed.Length > 0);
    }

    [Fact]
    public void Default_microphone_hotkey_is_valid() =>
        Assert.True(Hotkey.TryParse(PulseSettings.Default.Audio.MicMuteHotkey, out _));
}
