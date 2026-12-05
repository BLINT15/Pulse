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
        store.Update(s => s.WithMonitor("DISPLAY2", m => m with { Enabled = false })
                           .WithMonitor("DISPLAY3", m => m with { HiddenWidgets = [WidgetIds.Audio] }) with
        {
            SensorIntervalSeconds = 2,
            MediaWidget = s.MediaWidget with { Side = WidgetSide.Right, MaxSize = WidgetSize.Compact },
            Audio = s.Audio with { MicMuteHotkey = "Ctrl+Shift+F12", HiddenOutputs = ["{0.0.0.00000000}.{abc}"] },
        });

        var reloaded = new SettingsStore(FilePath);

        Assert.Equal("file", reloaded.LoadedFrom);
        Assert.Equal(2, reloaded.Current.SensorIntervalSeconds);
        Assert.Equal(WidgetSide.Right, reloaded.Current.MediaWidget.Side);
        Assert.Equal(WidgetSize.Compact, reloaded.Current.MediaWidget.MaxSize);
        Assert.False(reloaded.Current.Monitor("display2").Enabled); // device names are case-insensitive
        Assert.False(reloaded.Current.Monitor("DISPLAY3").Shows(WidgetIds.Audio));
        Assert.True(reloaded.Current.Monitor("DISPLAY3").Shows(WidgetIds.System));
        Assert.True(reloaded.Current.Monitor("DISPLAY1").Shows(WidgetIds.Media));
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
        Assert.True(a.AffectsTaskbar(a.WithMonitor("DISPLAY3", m => m with { Enabled = false })));
        Assert.True(a.AffectsTaskbar(a.WithMonitor("DISPLAY3", m => m with { HiddenWidgets = [WidgetIds.Media] })));
        Assert.False(a.AffectsTaskbar(a.WithMonitor("DISPLAY3", m => m))); // defaults are not stored
        Assert.True(a.AffectsTaskbar(a with { SystemWidget = a.SystemWidget with { MaxSize = WidgetSize.Icon } }));
        Assert.True(a.AffectsTaskbar(a with { AudioWidget = a.AudioWidget with { Enabled = false } }));
    }

    [Fact]
    public void Version_1_disabled_monitors_move_into_monitor_settings()
    {
        var s = SettingsStore.Deserialize("""{ "version": 1, "disabledMonitors": ["DISPLAY2"], "systemWidget": { "enabled": true, "side": "left" } }""");

        Assert.Equal(PulseSettings.CurrentVersion, s.Version);
        Assert.False(s.Monitor("DISPLAY2").Enabled);
        Assert.Null(s.DisabledMonitors);
        Assert.Equal(WidgetSize.Full, s.SystemWidget.MaxSize);
        string json = SettingsStore.Serialize(s);
        Assert.DoesNotContain("disabledMonitors", json);
        Assert.Contains("\"DISPLAY2\"", json);
    }

    [Fact]
    public void An_F4_file_gets_the_F5_defaults()
    {
        var s = SettingsStore.Deserialize("""{ "version": 2, "systemWidget": { "enabled": true, "side": "right" } }""");

        Assert.True(s.PomodoroWidget.Enabled);
        Assert.Equal(WidgetSide.Left, s.PomodoroWidget.Side);
        Assert.False(s.ClipboardWidget.Enabled);           // opt-in: it keeps what is copied
        Assert.True(s.Alerts.Enabled);
        Assert.Equal(85, s.Alerts.GpuTemperature.Threshold);
        Assert.Equal(25, s.Pomodoro.FocusMinutes);
        Assert.Equal(25, s.Clipboard.MaxItems);
        Assert.True(s.Fps.Enabled && s.Fps.OnlyFullscreen);
    }

    [Fact]
    public void A_null_clipboard_widget_stays_off()
    {
        var s = SettingsStore.Deserialize("""{ "clipboardWidget": null, "pomodoroWidget": null, "fps": null, "alerts": null }""");

        Assert.False(s.ClipboardWidget.Enabled);
        Assert.True(s.PomodoroWidget.Enabled);
        Assert.NotNull(s.Fps);
        Assert.Equal(AlertSettings.DefaultGpuTemperature, s.Alerts.GpuTemperature.Threshold);
    }

    [Fact]
    public void F5_values_are_clamped()
    {
        var s = SettingsStore.Deserialize("""
            {
              "alerts": { "gpuTemperature": { "threshold": 400 }, "memory": { "threshold": 0, "enabled": false }, "gpuMemory": null },
              "pomodoro": { "focusMinutes": 0, "shortBreakMinutes": 500, "longBreakEvery": 1 },
              "clipboard": { "maxItems": 31 }
            }
            """);

        Assert.Equal(110, s.Alerts.GpuTemperature.Threshold);
        Assert.Equal(AlertSettings.DefaultMemory, s.Alerts.Memory.Threshold);
        Assert.False(s.Alerts.Memory.Enabled);
        Assert.Equal(AlertSettings.DefaultGpuMemory, s.Alerts.GpuMemory.Threshold);
        Assert.Equal(25, s.Pomodoro.FocusMinutes);
        Assert.Equal(60, s.Pomodoro.ShortBreakMinutes);
        Assert.Equal(2, s.Pomodoro.LongBreakEvery);
        Assert.Equal(50, s.Clipboard.MaxItems);
    }

    [Fact]
    public void Monitor_settings_are_cleaned_up()
    {
        var s = SettingsStore.Deserialize("""
            { "monitors": {
                "DISPLAY1": { "enabled": true, "hiddenWidgets": [] },
                "DISPLAY2": { "hiddenWidgets": ["Media", "media", "clock", "audio"] } } }
            """);

        Assert.False(s.Monitors.ContainsKey("DISPLAY1")); // only the defaults: not stored
        Assert.Equal(["audio", "media"], s.Monitor("display2").HiddenWidgets);
    }

    [Fact]
    public void The_default_order_is_the_layout_of_the_earlier_versions()
    {
        var s = PulseSettings.Default with { ClipboardWidget = PulseSettings.Default.ClipboardWidget with { Enabled = true } };

        // The stopwatch joins the left side after the Pomodoro; the countdown too, once it has a date.
        Assert.Equal([WidgetIds.Media, WidgetIds.Pomodoro, WidgetIds.Timer], s.WidgetsOn(WidgetSide.Left));
        Assert.Equal([WidgetIds.Tools], s.WidgetsOn(WidgetSide.BesideStart));
        Assert.Equal([WidgetIds.Audio, WidgetIds.System, WidgetIds.Clipboard, WidgetIds.Mouse, WidgetIds.Headset], s.WidgetsOn(WidgetSide.Right));
        Assert.True(s.WidgetSeparators);
        Assert.Equal(IconStyle.Default, s.IconStyle);
        Assert.True(s.MediaButtons);
    }

    [Fact]
    public void A_widget_moves_one_place_within_its_side()
    {
        var s = PulseSettings.Default;

        var moved = s.MoveWidget(WidgetIds.Pomodoro, -1);

        Assert.Equal([WidgetIds.Pomodoro, WidgetIds.Media, WidgetIds.Timer], moved.WidgetsOn(WidgetSide.Left));
        Assert.Equal([WidgetIds.Audio, WidgetIds.System, WidgetIds.Mouse, WidgetIds.Headset], moved.WidgetsOn(WidgetSide.Right)); // the other sides stay
        Assert.Same(moved, moved.MoveWidget(WidgetIds.Pomodoro, -1)); // already first
        Assert.Same(moved, moved.MoveWidget(WidgetIds.Timer, +1));    // already last
        Assert.True(moved.AffectsTaskbar(s));
        Assert.Equal([WidgetIds.Media, WidgetIds.Pomodoro, WidgetIds.Timer], moved.MoveWidget(WidgetIds.Media, -1).WidgetsOn(WidgetSide.Left));
    }

    [Fact]
    public void Moving_skips_widgets_that_are_off_or_on_another_side()
    {
        // The toolbar joins the left side; the Pomodoro and the stopwatch between them in the order
        // are off, and the countdown has no date yet.
        var s = PulseSettings.Default with
        {
            PomodoroWidget = PulseSettings.Default.PomodoroWidget with { Enabled = false },
            TimerWidget = PulseSettings.Default.TimerWidget with { Enabled = false },
            ToolsWidget = PulseSettings.Default.ToolsWidget with { Side = WidgetSide.Left },
        };
        Assert.Equal([WidgetIds.Media, WidgetIds.Tools], s.WidgetsOn(WidgetSide.Left));

        var moved = s.MoveWidget(WidgetIds.Tools, -1);

        Assert.Equal([WidgetIds.Tools, WidgetIds.Media], moved.WidgetsOn(WidgetSide.Left));
        Assert.Equal([WidgetIds.Audio, WidgetIds.System, WidgetIds.Mouse, WidgetIds.Headset], moved.WidgetsOn(WidgetSide.Right));
    }

    [Fact]
    public void A_hand_edited_order_is_repaired()
    {
        var s = SettingsStore.Deserialize("""{ "widgetOrder": ["SYSTEM", "clock", "media", "system"] }""");
        Assert.Equal([WidgetIds.System, WidgetIds.Media, WidgetIds.Pomodoro, WidgetIds.Timer, WidgetIds.Countdown, WidgetIds.Tools,
                      WidgetIds.Home, WidgetIds.Audio, WidgetIds.Clipboard, WidgetIds.Mouse, WidgetIds.Headset], s.WidgetOrder);

        Assert.Equal(WidgetIds.DefaultOrder, SettingsStore.Deserialize("""{ "widgetOrder": null }""").WidgetOrder);
        // An older file has no order: the default one.
        Assert.Equal(WidgetIds.DefaultOrder, SettingsStore.Deserialize("""{ "sensorIntervalSeconds": 2 }""").WidgetOrder);
    }

    [Fact]
    public void Order_separators_button_style_and_media_buttons_are_saved()
    {
        var store = new SettingsStore(FilePath);
        store.Update(s => s.MoveWidget(WidgetIds.System, -1) with
        {
            WidgetSeparators = false,
            IconStyle = IconStyle.Circle,
            MediaButtons = false,
        });

        string json = File.ReadAllText(FilePath);
        Assert.Contains("\"iconStyle\": \"circle\"", json);
        Assert.Contains("\"widgetSeparators\": false", json);
        Assert.Contains("\"mediaButtons\": false", json);

        var reloaded = new SettingsStore(FilePath).Current;
        Assert.Equal([WidgetIds.System, WidgetIds.Audio, WidgetIds.Mouse, WidgetIds.Headset], reloaded.WidgetsOn(WidgetSide.Right));
        Assert.False(reloaded.WidgetSeparators);
        Assert.Equal(IconStyle.Circle, reloaded.IconStyle);
        Assert.False(reloaded.MediaButtons);
    }

    [Fact]
    public void The_new_looks_rebuild_the_taskbar()
    {
        var a = PulseSettings.Default;

        Assert.True(a.AffectsTaskbar(a with { WidgetSeparators = false }));
        Assert.True(a.AffectsTaskbar(a with { IconStyle = IconStyle.Accent }));
        Assert.True(a.AffectsTaskbar(a with { MediaButtons = false }));
        Assert.False(a.AffectsTaskbar(a with { WidgetOrder = [.. WidgetIds.DefaultOrder] })); // same order, new array
    }

    [Fact]
    public void An_older_order_gets_the_new_widgets_at_its_end()
    {
        var s = SettingsStore.Deserialize("""{ "widgetOrder": ["media", "pomodoro", "tools", "audio", "system", "clipboard"] }""");

        Assert.Equal([WidgetIds.Media, WidgetIds.Pomodoro, WidgetIds.Tools, WidgetIds.Audio, WidgetIds.System, WidgetIds.Clipboard,
                      WidgetIds.Timer, WidgetIds.Countdown, WidgetIds.Home, WidgetIds.Mouse, WidgetIds.Headset], s.WidgetOrder);
        Assert.Equal([WidgetIds.Media, WidgetIds.Pomodoro, WidgetIds.Timer], s.WidgetsOn(WidgetSide.Left));
    }

    [Fact]
    public void The_headset_battery_follows_the_mouse_on_the_right()
    {
        var s = PulseSettings.Default;
        Assert.True(s.HeadsetWidget.Enabled);
        Assert.Equal([WidgetIds.Mouse, WidgetIds.Headset], s.WidgetsOn(WidgetSide.Right).TakeLast(2));
        Assert.Same(s.HeadsetWidget, s.Widget(WidgetIds.Headset));

        var off = SettingsStore.Deserialize("""{ "headsetWidget": { "enabled": false } }""");
        Assert.False(off.ShowsWidget(WidgetIds.Headset));
        Assert.True(off.AffectsTaskbar(s));
        Assert.True(off.ShowsWidget(WidgetIds.Mouse)); // each on its own
    }

    [Fact]
    public void The_mouse_battery_sits_near_the_right_end_and_can_be_turned_off()
    {
        var s = PulseSettings.Default;
        Assert.True(s.MouseWidget.Enabled);
        Assert.Equal(WidgetSide.Right, s.MouseWidget.Side);
        Assert.Equal(WidgetIds.Mouse, s.WidgetsOn(WidgetSide.Right)[^2]); // the headset after it
        Assert.Same(s.MouseWidget, s.Widget(WidgetIds.Mouse));

        var off = SettingsStore.Deserialize("""{ "mouseWidget": { "enabled": false, "side": "left", "maxSize": "icon" } }""");
        Assert.False(off.ShowsWidget(WidgetIds.Mouse));
        Assert.Equal(WidgetSize.Icon, off.MouseWidget.MaxSize);
        Assert.True(off.AffectsTaskbar(s));
        Assert.DoesNotContain(WidgetIds.Mouse, off.WidgetsOn(WidgetSide.Left));

        // A file from before the battery widgets: they are on, and last in the order.
        var older = SettingsStore.Deserialize("""{ "widgetOrder": ["media", "audio", "system"] }""");
        Assert.True(older.MouseWidget.Enabled);
        Assert.Equal([WidgetIds.Mouse, WidgetIds.Headset], older.WidgetOrder[^2..]);
    }

    [Fact]
    public void The_countdown_is_on_the_taskbar_once_it_has_a_date()
    {
        var none = PulseSettings.Default;
        var one = none with { Countdown = none.Countdown with { Dates = [new() { Id = "x", Date = new DateTime(2026, 12, 31) }] } };

        Assert.False(none.ShowsWidget(WidgetIds.Countdown));
        Assert.True(one.ShowsWidget(WidgetIds.Countdown));
        Assert.Contains(WidgetIds.Countdown, one.WidgetsOn(WidgetSide.Left));
        Assert.True(one.AffectsTaskbar(none));
        // Another date, a new name or a new choice only redraws it; a new format changes its width.
        var two = one with { Countdown = one.Countdown with { Dates = [.. one.Countdown.Dates, new() { Id = "y", Date = new DateTime(2027, 1, 1) }], Shown = "y" } };
        Assert.False(two.AffectsTaskbar(one));
        Assert.True(one.AffectsTaskbar(one with { Countdown = one.Countdown with { Format = CountdownFormat.Seconds } }));
        Assert.False(one.AffectsTaskbar(one with { Timer = new TimerSettings { Mode = TimerMode.Timer, Seconds = 60 } }));
    }

    [Fact]
    public void Timer_and_countdown_settings_are_saved()
    {
        var store = new SettingsStore(FilePath);
        store.Update(s => s with
        {
            Timer = new TimerSettings { Mode = TimerMode.Timer, Seconds = 450, Sound = false },
            Countdown = new CountdownSettings
            {
                Dates = [new() { Id = "nye", Name = "Szilveszter", Date = new DateTime(2026, 12, 31, 0, 0, 0), Yearly = true }],
                Shown = "nye",
                Format = CountdownFormat.Seconds,
            },
        });

        string json = File.ReadAllText(FilePath);
        Assert.Contains("\"mode\": \"timer\"", json);
        Assert.Contains("\"date\": \"2026-12-31T00:00:00\"", json);
        Assert.Contains("\"format\": \"seconds\"", json);

        var reloaded = new SettingsStore(FilePath).Current;
        Assert.Equal(new TimerSettings { Mode = TimerMode.Timer, Seconds = 450, Sound = false }, reloaded.Timer);
        var date = Assert.Single(reloaded.Countdown.Dates);
        Assert.Equal(("nye", "Szilveszter", new DateTime(2026, 12, 31), true), (date.Id, date.Name, date.Date, date.Yearly));
        Assert.Equal("nye", reloaded.Countdown.Shown);
        Assert.Equal(CountdownFormat.Seconds, reloaded.Countdown.Format);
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
    public void Automatic_updates_are_on_by_default_and_an_old_file_keeps_them_on()
    {
        Assert.True(PulseSettings.Default.Updates.Automatic);
        // A settings file from before updates existed has no "updates" section.
        Assert.True(SettingsStore.Deserialize("""{ "sensorIntervalSeconds": 2 }""").Updates.Automatic);
        var off = PulseSettings.Default with { Updates = new UpdateSettings { Automatic = false } };
        Assert.False(SettingsStore.Deserialize(SettingsStore.Serialize(off)).Updates.Automatic);
        Assert.False(off.AffectsTaskbar(PulseSettings.Default));
    }

    [Fact]
    public void Default_microphone_hotkey_is_valid() =>
        Assert.True(Hotkey.TryParse(PulseSettings.Default.Audio.MicMuteHotkey, out _));
}
