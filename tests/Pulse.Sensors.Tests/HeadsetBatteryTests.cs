using Pulse.Sensors.Interop;
using Pulse.Sensors.Peripherals;

namespace Pulse.Sensors.Tests;

public class HeadsetBatteryTests
{
    /// <summary>An input report 0x07 carrying <paramref name="fragment"/>, padded with leftovers as the dongle does.</summary>
    private static byte[] Input(params byte[] fragment)
    {
        var r = new byte[AudezeMaxwell.ReportLength];
        Array.Fill(r, (byte)0xEE); // old bytes after the fragment must be ignored
        r[0] = AudezeMaxwell.InputReport;
        r[1] = (byte)fragment.Length;
        r[2] = AudezeMaxwell.RouteHeadset;
        fragment.CopyTo(r, 3);
        return r;
    }

    private static List<byte[]> Drain(AudezeMaxwell.MessageStream stream)
    {
        var all = new List<byte[]>();
        while (stream.Next() is { } m) all.Add(m);
        return all;
    }

    [Fact]
    public void The_battery_request_is_one_62_byte_output_report()
    {
        var r = AudezeMaxwell.BatteryRequest();
        Assert.Equal(62, r.Length);
        // As sent to the Maxwell's dongle: report 06, 7 bytes, to the headset (80), message 05 5A 03 00 D6 0C 00.
        Assert.Equal([0x06, 0x07, 0x80, 0x05, 0x5A, 0x03, 0x00, 0xD6, 0x0C, 0x00], r[..10]);
        Assert.All(r[10..], b => Assert.Equal(0, b));
    }

    [Fact]
    public void The_reply_gives_the_percentage()
    {
        // The acknowledgement and the result in one report, as the Maxwell answered (53%).
        var stream = new AudezeMaxwell.MessageStream();
        stream.Add(Input(0x05, 0x5B, 0x03, 0x00, 0xD6, 0x0C, 0x00, 0x05, 0x5D, 0x05, 0x00, 0xD6, 0x0C, 0x00, 0x00, 0x35));

        var messages = Drain(stream);
        Assert.Equal(2, messages.Count);
        Assert.Null(AudezeMaxwell.BatteryPercent(messages[0]));
        Assert.False(AudezeMaxwell.BatteryRefused(messages[0])); // status 00: accepted
        Assert.Equal(53, AudezeMaxwell.BatteryPercent(messages[1]));
    }

    [Fact]
    public void Notifications_before_the_reply_are_skipped()
    {
        // Right after switching on, the headset sends link notices (5C) and other results (5D) first.
        var stream = new AudezeMaxwell.MessageStream();
        stream.Add(Input(0x05, 0x5C, 0x03, 0x00, 0x80, 0x2C, 0x01,
                         0x05, 0x5D, 0x05, 0x00, 0xB1, 0x2C, 0x00, 0x02, 0x01));
        stream.Add(Input(0x05, 0x5D, 0x05, 0x00, 0xD6, 0x0C, 0x00, 0x00, 0x64));

        var percents = Drain(stream).Select(m => AudezeMaxwell.BatteryPercent(m)).ToList();
        Assert.Equal([null, null, 100], percents);
    }

    [Fact]
    public void A_message_can_span_reports_and_empty_reports_carry_nothing()
    {
        var stream = new AudezeMaxwell.MessageStream();
        stream.Add(Input(0x05, 0x5D, 0x05, 0x00, 0xD6));
        Assert.Null(stream.Next());
        stream.Add(Input()); // length 0: nothing new, whatever the rest says
        Assert.Null(stream.Next());
        stream.Add(Input(0x0C, 0x00, 0x00, 0x2A));

        Assert.Equal(42, AudezeMaxwell.BatteryPercent(stream.Next()!));
        Assert.Null(stream.Next());
    }

    [Fact]
    public void Bad_reports_and_stray_bytes_are_ignored()
    {
        var stream = new AudezeMaxwell.MessageStream();
        var wrongId = Input(0x05, 0x5D, 0x05, 0x00, 0xD6, 0x0C, 0x00, 0x00, 0x10);
        wrongId[0] = 0x06;
        stream.Add(wrongId);
        var tooLong = Input(0x05);
        tooLong[1] = 60; // more than fits
        stream.Add(tooLong);
        Assert.Null(stream.Next());

        stream.Add(Input(0x00, 0x13, 0x05, 0x5D, 0x05, 0x00, 0xD6, 0x0C, 0x00, 0x00, 0x07));
        Assert.Equal(7, AudezeMaxwell.BatteryPercent(stream.Next()!));
    }

    [Fact]
    public void A_refusal_and_an_impossible_level()
    {
        Assert.True(AudezeMaxwell.BatteryRefused([0x05, 0x5B, 0x03, 0x00, 0xD6, 0x0C, 0x01]));
        Assert.False(AudezeMaxwell.BatteryRefused([0x05, 0x5B, 0x03, 0x00, 0x01, 0x09, 0x01])); // another command
        Assert.Equal(100, AudezeMaxwell.BatteryPercent([0x05, 0x5D, 0x05, 0x00, 0xD6, 0x0C, 0x00, 0x00, 0xC8]));
        Assert.Null(AudezeMaxwell.BatteryPercent([0x05, 0x5D, 0x05, 0x00, 0xD6, 0x0C, 0x00, 0x00])); // cut short
    }

    [Fact]
    public void Maxwell_dongles_and_their_control_collection()
    {
        Assert.Equal("Maxwell", AudezeMaxwell.Model(0x4B19));
        Assert.Equal("Maxwell", AudezeMaxwell.Model(0x4B18));
        Assert.Equal("Maxwell 2", AudezeMaxwell.Model(0x4B29));
        Assert.Null(AudezeMaxwell.Model(0x1234));

        Assert.True(AudezeMaxwell.IsControl(0xFF13, 62, 62));
        Assert.False(AudezeMaxwell.IsControl(0x000C, 2, 0)); // its media keys
        Assert.False(AudezeMaxwell.IsControl(0x000B, 2, 2)); // its telephony buttons

        // The dongle's path with the headset off and on (then it is a composite device).
        Assert.Equal(0x4B19, HidNative.ProductId(@"\\?\HID#VID_3329&PID_4B19&Col02#6&abc&0&0001#{guid}"));
        Assert.Equal(0x4B19, HidNative.ProductId(@"\\?\hid#vid_3329&pid_4b19&mi_00&col02#7&def&0&0001#{guid}"));
        Assert.Equal(-1, HidNative.ProductId(@"\\?\HID#VID_3329#x"));
    }
}
