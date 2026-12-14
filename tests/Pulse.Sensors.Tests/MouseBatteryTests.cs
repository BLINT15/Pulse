using Pulse.Sensors.Peripherals;

namespace Pulse.Sensors.Tests;

public class MouseBatteryTests
{
    private static byte[] Long(params byte[] head)
    {
        var r = new byte[HidPp.LongLength];
        head.CopyTo(r, 0);
        return r;
    }

    [Fact]
    public void A_request_is_short_when_its_parameters_fit()
    {
        // Ping (root feature, function 1) of the device on slot 1, with our software id 0x0A.
        Assert.Equal([0x10, 0x01, 0x00, 0x1A, 0x00, 0x00, 0x5A], HidPp.Request(1, 0, 1, [0, 0, 0x5A]));

        var longer = HidPp.Request(1, 6, 1, [1, 2, 3, 4]);
        Assert.Equal(HidPp.LongLength, longer.Length);
        Assert.Equal([0x11, 0x01, 0x06, 0x1A, 1, 2, 3, 4], longer[..8]);

        // Without a short collection everything goes long.
        Assert.Equal(0x11, HidPp.Request(1, 0, 1, [], shortAllowed: false)[0]);
        Assert.Throws<ArgumentException>(() => HidPp.Request(1, 0, 1, new byte[17]));
    }

    [Fact]
    public void A_reply_must_match_the_device_the_feature_and_our_function_byte()
    {
        var request = HidPp.Request(1, 0, 1, [0, 0, 0x5A]);

        var reply = HidPp.Match(Long(0x11, 0x01, 0x00, 0x1A, 4, 2, 0x5A), request);
        Assert.Equal(ReplyKind.Reply, reply.Kind);
        Assert.Equal([4, 2, 0x5A], reply.Payload[..3]);

        Assert.Equal(ReplyKind.None, HidPp.Match(Long(0x11, 0x02, 0x00, 0x1A, 4, 2), request).Kind); // another device
        Assert.Equal(ReplyKind.None, HidPp.Match(Long(0x11, 0x01, 0x00, 0x13, 4, 2), request).Kind); // G HUB's software id
        Assert.Equal(ReplyKind.None, HidPp.Match(Long(0x11, 0x01, 0x06, 0x1A, 4, 2), request).Kind); // another feature
        Assert.Equal(ReplyKind.None, HidPp.Match([0x11, 0x01], request).Kind);                       // too short
        Assert.Equal(ReplyKind.None, HidPp.Match(Long(0x20, 0x01, 0x00, 0x1A, 4, 2), request).Kind); // not HID++
    }

    [Fact]
    public void Errors_of_both_protocol_versions_are_recognized()
    {
        var request = HidPp.Request(2, 0, 1, [0, 0, 0x5A]);

        // An empty slot of the receiver: HID++ 1.0 error 0x08 (as a LIGHTSPEED receiver answers).
        var empty = HidPp.Match([0x10, 0x02, 0x8F, 0x00, 0x1A, 0x08, 0x00], request);
        Assert.Equal(ReplyKind.Error, empty.Kind);
        Assert.Equal(0x08, empty.ErrorCode);

        // HID++ 2.0: feature index 0xFF, then the request's feature index and function byte.
        var unsupported = HidPp.Match(Long(0x11, 0x02, 0xFF, 0x00, 0x1A, 0x05), request);
        Assert.Equal(ReplyKind.Error, unsupported.Kind);
        Assert.Equal(0x05, unsupported.ErrorCode);

        // Someone else's error is not ours.
        Assert.Equal(ReplyKind.None, HidPp.Match([0x10, 0x02, 0x8F, 0x00, 0x13, 0x08, 0x00], request).Kind);
    }

    [Fact]
    public void Events_have_software_id_zero()
    {
        var battery = Long(0x11, 0x01, 0x06, 0x00, 55, 0x04, 0x00, 0x00);
        Assert.Equal([55, 0x04, 0x00, 0x00], HidPp.Event(battery, device: 1, feature: 6)![..4]);

        Assert.Null(HidPp.Event(battery, device: 2, feature: 6));
        Assert.Null(HidPp.Event(battery, device: 1, feature: 5));
        Assert.Null(HidPp.Event(Long(0x11, 0x01, 0x06, 0x1A, 55), device: 1, feature: 6)); // a reply to us, not an event
    }

    [Fact]
    public void A_receiver_tells_when_a_device_links_up_or_goes_away()
    {
        Assert.Equal(((byte)1, true), HidPp.Connection([0x10, 0x01, 0x41, 0x0C, 0x02, 0x9B, 0x40]));
        Assert.Equal(((byte)1, false), HidPp.Connection([0x10, 0x01, 0x41, 0x0C, 0x42, 0x9B, 0x40]));
        Assert.Null(HidPp.Connection([0x10, 0x01, 0x40, 0x0C, 0x02, 0x9B, 0x40]));
        Assert.Null(HidPp.Connection(Long(0x11, 0x01, 0x41, 0x0C, 0x02)));
    }

    [Fact]
    public void Unified_battery_gives_the_measured_percentage_and_charging()
    {
        // A typical answer: 99%, level "full", discharging, no external power.
        Assert.Equal(new BatteryReading(99, false, ChargeState.Discharging), HidPp.ParseUnifiedBattery([99, 0x08, 0, 0], stateOfCharge: true));
        Assert.Equal(new BatteryReading(55, false, ChargeState.Charging), HidPp.ParseUnifiedBattery([55, 0x04, 1, 1], true));
        Assert.Equal(new BatteryReading(70, false, ChargeState.Charging), HidPp.ParseUnifiedBattery([70, 0x04, 2, 1], true));
        Assert.Equal(new BatteryReading(100, false, ChargeState.Full), HidPp.ParseUnifiedBattery([100, 0x08, 3, 1], true));
        Assert.Null(HidPp.ParseUnifiedBattery([99, 0x08], true));
    }

    [Fact]
    public void Unified_battery_without_a_state_of_charge_is_estimated_from_its_level()
    {
        Assert.Equal(new BatteryReading(15, true, ChargeState.Discharging), HidPp.ParseUnifiedBattery([0, 0x02, 0, 0], stateOfCharge: false));
        Assert.Equal(new BatteryReading(5, true, ChargeState.Discharging), HidPp.ParseUnifiedBattery([0, 0x01, 0, 0], false));
        Assert.Equal(new BatteryReading(60, true, ChargeState.Charging), HidPp.ParseUnifiedBattery([0, 0x04, 1, 0], false));
        Assert.Equal(new BatteryReading(100, true, ChargeState.Full), HidPp.ParseUnifiedBattery([0, 0x04, 3, 0], false));
        Assert.Null(HidPp.ParseUnifiedBattery([0, 0x00, 0, 0], false));
        // A nonsense percentage falls back to the level.
        Assert.Equal(new BatteryReading(60, true, ChargeState.Discharging), HidPp.ParseUnifiedBattery([200, 0x04, 0, 0], true));

        Assert.True(HidPp.HasStateOfCharge([0x0F, 0x03]));
        Assert.False(HidPp.HasStateOfCharge([0x0F, 0x01]));
        Assert.False(HidPp.HasStateOfCharge([0x0F]));
    }

    [Fact]
    public void Battery_status_of_older_devices()
    {
        Assert.Equal(new BatteryReading(50, false, ChargeState.Discharging), HidPp.ParseBatteryStatus([50, 30, 0]));
        Assert.Equal(new BatteryReading(80, false, ChargeState.Charging), HidPp.ParseBatteryStatus([80, 90, 1]));
        Assert.Equal(new BatteryReading(90, false, ChargeState.Charging), HidPp.ParseBatteryStatus([90, 100, 2]));
        Assert.Equal(new BatteryReading(100, false, ChargeState.Full), HidPp.ParseBatteryStatus([0, 0, 3]));
        Assert.Null(HidPp.ParseBatteryStatus([0, 0, 0])); // the device does not know yet
        Assert.Null(HidPp.ParseBatteryStatus([50, 30]));
    }

    [Fact]
    public void Battery_voltage_gives_an_estimate()
    {
        var r = HidPp.ParseBatteryVoltage([0x10, 0x04, 0x80])!.Value; // 4100 mV, external power
        Assert.True(r.Estimated);
        Assert.Equal(ChargeState.Charging, r.Charge);
        Assert.Equal(95, r.Percent);

        Assert.Equal(ChargeState.Discharging, HidPp.ParseBatteryVoltage([0x0E, 0xE2, 0x00])!.Value.Charge); // 3810 mV
        Assert.Equal(50, HidPp.ParseBatteryVoltage([0x0E, 0xE2, 0x00])!.Value.Percent);
        Assert.Null(HidPp.ParseBatteryVoltage([0x00, 0x10, 0x00])); // not a cell voltage
    }

    [Fact]
    public void The_voltage_curve_falls_steadily_from_full_to_empty()
    {
        Assert.Equal(100, HidPp.VoltageToPercent(4250));
        Assert.Equal(100, HidPp.VoltageToPercent(4150));
        Assert.Equal(0, HidPp.VoltageToPercent(3400));
        Assert.Equal(0, HidPp.VoltageToPercent(3000));
        Assert.Equal(45, HidPp.VoltageToPercent(3795));

        int last = 0;
        for (int mv = 3000; mv <= 4300; mv += 5)
        {
            int p = HidPp.VoltageToPercent(mv);
            Assert.InRange(p, last, 100);
            last = p;
        }
    }

    [Fact]
    public void The_name_is_read_in_chunks()
    {
        byte[] chunk = [(byte)'M', (byte)'O', (byte)'U', (byte)'S', (byte)'E', (byte)' ', (byte)'1', 0, 0, 0];
        Assert.Equal("MOUSE 1", HidPp.NameChunk(chunk, 7));
        Assert.Equal("MOU", HidPp.NameChunk(chunk, 3));
        Assert.Equal("A?B", HidPp.NameChunk([(byte)'A', 0x07, (byte)'B'], 10));
        Assert.Equal("", HidPp.NameChunk(chunk, 0));
    }

    [Fact]
    public void Yellow_below_20_red_below_10()
    {
        Assert.Equal(BatteryLevel.Critical, BatteryState.LevelOf(0));
        Assert.Equal(BatteryLevel.Critical, BatteryState.LevelOf(9));
        Assert.Equal(BatteryLevel.Low, BatteryState.LevelOf(10));
        Assert.Equal(BatteryLevel.Low, BatteryState.LevelOf(19));
        Assert.Equal(BatteryLevel.Normal, BatteryState.LevelOf(20));
        Assert.Equal(BatteryLevel.Normal, BatteryState.LevelOf(100));

        Assert.False(BatteryState.None.Known);
        var low = new BatteryState { Battery = new BatteryReading(12, false, ChargeState.Discharging) };
        Assert.True(low.Known);
        Assert.Equal(BatteryLevel.Low, low.Level);
        Assert.False(low.Online);
    }

    [Fact]
    public void The_two_HID_collections_of_one_receiver_share_a_key()
    {
        const string guid = "{4d1e55b2-f16f-11cf-88cb-001111000030}";
        string shortPath = $@"\\?\HID#VID_046D&PID_1234&MI_02&Col01#8&abc123&0&0000#{guid}";
        string longPath = $@"\\?\HID#VID_046D&PID_1234&MI_02&Col02#8&abc123&0&0001#{guid}";
        string webcam = $@"\\?\HID#VID_046D&PID_5678&MI_02&Col01#7&def456&0&0000#{guid}";

        Assert.Equal(@"VID_046D&PID_1234&MI_02#8&ABC123&0", HidPpLink.InterfaceKey(shortPath));
        Assert.Equal(HidPpLink.InterfaceKey(shortPath), HidPpLink.InterfaceKey(longPath));
        Assert.NotEqual(HidPpLink.InterfaceKey(shortPath), HidPpLink.InterfaceKey(webcam));
    }

    [Fact]
    public void Only_7_and_20_byte_vendor_collections_speak_HID_plus_plus()
    {
        Assert.True(HidPpLink.IsHidPp(0xFF00, 7, 7));
        Assert.True(HidPpLink.IsHidPp(0xFF00, 20, 20));
        Assert.True(HidPpLink.IsHidPp(0xFF43, 20, 20));  // Bluetooth
        Assert.False(HidPpLink.IsHidPp(0xFF00, 5, 5));   // the webcam's vendor collection
        Assert.False(HidPpLink.IsHidPp(0xFF01, 32, 0));
        Assert.False(HidPpLink.IsHidPp(0x000B, 2, 2));
    }

    [Fact]
    public void A_late_reply_to_another_software_id_does_not_answer_the_next_request()
    {
        // Two feature lookups look alike; only the software id tells them apart.
        var first = HidPp.WithSoftwareId(HidPp.Request(1, 0, 0, [0x10, 0x04]), 0x0A);
        var second = HidPp.WithSoftwareId(HidPp.Request(1, 0, 0, [0x10, 0x00]), 0x0B);
        var lateReplyToFirst = Long(0x11, 0x01, 0x00, 0x0A, 7, 0, 0);

        Assert.Equal(ReplyKind.Reply, HidPp.Match(lateReplyToFirst, first).Kind);
        Assert.Equal(ReplyKind.None, HidPp.Match(lateReplyToFirst, second).Kind);
        Assert.Equal(0x0B, second[3]);
        Assert.Equal(0x1B, HidPp.WithSoftwareId(HidPp.Request(1, 0, 1, [0, 0, 0x5A]), 0x0B)[3]); // the function stays
    }

    [Theory]
    [InlineData(true, 0, null, true)]    // older receiver: HID++ 1.0 error to the 2.0 ping
    [InlineData(false, 1, null, true)]   // protocol 1.x
    [InlineData(false, 4, 7, true)]      // newer receiver: HID++ 4.2 and type "receiver"
    [InlineData(false, 4, 3, false)]     // a mouse on its cable
    [InlineData(false, 4, null, false)]  // 2.0+ without a name feature: a device
    public void Tells_a_receiver_from_a_device_on_its_cable(bool error, byte protocol, int? type, bool receiver) =>
        Assert.Equal(receiver, HidPp.IsReceiver(error ? ReplyKind.Error : ReplyKind.Reply, protocol, type));
}
