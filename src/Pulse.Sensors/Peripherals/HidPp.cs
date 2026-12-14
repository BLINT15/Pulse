namespace Pulse.Sensors.Peripherals;

/// <summary>How a reply to a HID++ request turned out.</summary>
internal enum ReplyKind { None, Reply, Error }

/// <summary>A report matched against a request: not its answer, the answer (payload), or an error code.</summary>
internal readonly record struct HidPpReply(ReplyKind Kind, byte[] Payload, byte ErrorCode)
{
    public static HidPpReply None { get; } = new(ReplyKind.None, [], 0);
}

/// <summary>Charging state of a battery; Unknown: the device does not tell (a headset that only gives its level).</summary>
public enum ChargeState { Discharging, Charging, Full, Unknown }

/// <summary>One battery reading of a device.</summary>
/// <param name="Estimated">The percentage is worked out from a level or a voltage, not measured.</param>
public readonly record struct BatteryReading(int Percent, bool Estimated, ChargeState Charge);

/// <summary>
/// Logitech HID++ messages: building requests and reading replies, events and battery values.
/// Pure (no I/O). A message is [report id, device index, feature index, function &lt;&lt; 4 | software
/// id, parameters...]: 7 bytes short (0x10) or 20 bytes long (0x11). Device index 0xFF is the
/// receiver itself (or a device on its own cable or Bluetooth link), 1-6 the devices paired to
/// a receiver.
/// </summary>
internal static class HidPp
{
    public const byte ShortId = 0x10;
    public const byte LongId = 0x11;
    public const int ShortLength = 7;
    public const int LongLength = 20;

    public const byte Receiver = 0xFF;

    /// <summary>Our software id (1-15): tells our replies from those of other software (G HUB, Options+).</summary>
    public const byte SoftwareId = 0x0A;

    /// <summary>HID++ 2.0 error: feature index 0xFF, then the request's feature index and function byte, then the code.</summary>
    public const byte Error20 = 0xFF;

    /// <summary>HID++ 1.0 error (a receiver answering for a device it cannot reach, or for itself).</summary>
    public const byte Error10 = 0x8F;

    /// <summary>HID++ 1.0 notification of a receiver: a device's link came up or went down.</summary>
    public const byte DeviceConnection = 0x41;

    // Feature ids (HID++ 2.0).
    public const ushort Root = 0x0000;
    public const ushort DeviceName = 0x0005;
    public const ushort BatteryStatus = 0x1000;
    public const ushort BatteryVoltage = 0x1001;
    public const ushort UnifiedBattery = 0x1004;

    /// <summary>Device types of DEVICE_NAME (0x0005) function 2 that count as a mouse: mouse, trackpad, trackball.</summary>
    public static bool IsPointer(int deviceType) => deviceType is 3 or 4 or 5;

    /// <summary>Device type of DEVICE_NAME function 2 for a receiver.</summary>
    public const int ReceiverType = 7;

    /// <summary>
    /// Whether the interface is a receiver (its devices sit in slots 1-6) rather than a device on
    /// its own cable. Older receivers answer a ping to themselves with HID++ 1.0 (an error to the
    /// 2.0 request, or protocol 1); newer LIGHTSPEED ones speak HID++ 2.0+ themselves and
    /// call themselves a receiver in DEVICE_NAME. <paramref name="deviceType"/> is null when unknown.
    /// </summary>
    public static bool IsReceiver(ReplyKind ping, byte protocol, int? deviceType) =>
        ping == ReplyKind.Error || protocol < 2 || deviceType == ReceiverType;

    /// <summary>A request; short when the parameters fit (and a short collection exists), long otherwise.</summary>
    public static byte[] Request(byte device, byte feature, byte function, ReadOnlySpan<byte> parameters, bool shortAllowed = true)
    {
        bool isShort = shortAllowed && parameters.Length <= ShortLength - 4;
        if (parameters.Length > LongLength - 4) throw new ArgumentException("too many parameters", nameof(parameters));
        var report = new byte[isShort ? ShortLength : LongLength];
        report[0] = isShort ? ShortId : LongId;
        report[1] = device;
        report[2] = feature;
        report[3] = (byte)((function << 4) | SoftwareId);
        parameters.CopyTo(report.AsSpan(4));
        return report;
    }

    /// <summary>Our software ids, used in turn, so that a reply arriving after its request timed out
    /// never passes for the answer to the next request (feature lookups all look alike).</summary>
    public static ReadOnlySpan<byte> SoftwareIds => [0x0A, 0x0B, 0x0C, 0x0D];

    /// <summary>The request with another of our software ids.</summary>
    public static byte[] WithSoftwareId(byte[] request, byte softwareId)
    {
        request[3] = (byte)((request[3] & 0xF0) | (softwareId & 0x0F));
        return request;
    }

    /// <summary>Whether <paramref name="report"/> answers <paramref name="request"/>, and how.</summary>
    public static HidPpReply Match(ReadOnlySpan<byte> report, ReadOnlySpan<byte> request)
    {
        if (report.Length < ShortLength || request.Length < 4) return HidPpReply.None;
        if (report[0] is not (ShortId or LongId) || report[1] != request[1]) return HidPpReply.None;

        if ((report[2] == Error20 || report[2] == Error10) && report[3] == request[2] && report[4] == request[3])
            return new HidPpReply(ReplyKind.Error, [], report[5]);
        if (report[2] == request[2] && report[3] == request[3])
            return new HidPpReply(ReplyKind.Reply, report[4..].ToArray(), 0);
        return HidPpReply.None;
    }

    /// <summary>
    /// An event the device sent on its own (software id 0) from feature index
    /// <paramref name="feature"/>: its payload, or null.
    /// </summary>
    public static byte[]? Event(ReadOnlySpan<byte> report, byte device, byte feature)
    {
        if (report.Length < ShortLength || report[0] is not (ShortId or LongId)) return null;
        if (report[1] != device || report[2] != feature || (report[3] & 0x0F) != 0) return null;
        return report[4..].ToArray();
    }

    /// <summary>A receiver's "device connection" notice: which device, and whether its link is up.</summary>
    public static (byte Device, bool Linked)? Connection(ReadOnlySpan<byte> report)
    {
        if (report.Length < ShortLength || report[0] != ShortId || report[2] != DeviceConnection) return null;
        return (report[1], (report[4] & 0x40) == 0);
    }

    // ---- battery features ------------------------------------------------------------------

    /// <summary>
    /// UNIFIED_BATTERY (0x1004) status (function 1, and its event): [state of charge %, level
    /// bits (1 critical, 2 low, 4 good, 8 full), charging status (0 discharging, 1 charging, 2
    /// slow charging, 3 complete, 4 error), external power]. Without a measured state of charge
    /// (capabilities flag) the level gives an estimate.
    /// </summary>
    public static BatteryReading? ParseUnifiedBattery(ReadOnlySpan<byte> payload, bool stateOfCharge)
    {
        if (payload.Length < 3) return null;
        var charge = payload[2] switch
        {
            1 or 2 => ChargeState.Charging,
            3 => ChargeState.Full,
            _ => ChargeState.Discharging,
        };
        if (stateOfCharge && payload[0] <= 100) return new BatteryReading(payload[0], false, charge);

        int? fromLevel = payload[1] switch
        {
            var l when (l & 0x08) != 0 => 100,
            var l when (l & 0x04) != 0 => 60,
            var l when (l & 0x02) != 0 => 15,
            var l when (l & 0x01) != 0 => 5,
            _ => null,
        };
        if (charge == ChargeState.Full) fromLevel = 100;
        return fromLevel is { } p ? new BatteryReading(p, true, charge) : null;
    }

    /// <summary>UNIFIED_BATTERY capabilities (function 0): flag bit 1 means the state of charge is measured.</summary>
    public static bool HasStateOfCharge(ReadOnlySpan<byte> capabilities) => capabilities.Length >= 2 && (capabilities[1] & 0x02) != 0;

    /// <summary>
    /// BATTERY_STATUS (0x1000) function 0 (and its event): [level %, next level %, status: 0
    /// discharging, 1 recharging, 2 almost full, 3 full, 4 slow recharge, 5-6 errors].
    /// </summary>
    public static BatteryReading? ParseBatteryStatus(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 3) return null;
        var charge = payload[2] switch
        {
            1 or 2 or 4 => ChargeState.Charging,
            3 => ChargeState.Full,
            _ => ChargeState.Discharging,
        };
        int percent = payload[0];
        if (percent == 0 && charge == ChargeState.Full) percent = 100;
        if (percent is 0 or > 100) return null; // 0: the device does not know (yet)
        return new BatteryReading(percent, false, charge);
    }

    /// <summary>
    /// BATTERY_VOLTAGE (0x1001) function 0 (and its event): [voltage mV, big endian, 2 bytes,
    /// flags: bit 7 external power]. The percentage is an estimate from the voltage.
    /// </summary>
    public static BatteryReading? ParseBatteryVoltage(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 3) return null;
        int millivolts = (payload[0] << 8) | payload[1];
        if (millivolts is < 2500 or > 5000) return null;
        bool external = (payload[2] & 0x80) != 0;
        return new BatteryReading(VoltageToPercent(millivolts), true, external ? ChargeState.Charging : ChargeState.Discharging);
    }

    /// <summary>A typical lithium-polymer cell: millivolts at the given percentages (falling).</summary>
    private static readonly (int Millivolts, int Percent)[] Curve =
    [
        (4150, 100), (4050, 90), (3970, 80), (3900, 70), (3850, 60), (3810, 50),
        (3780, 40), (3750, 30), (3720, 20), (3680, 10), (3600, 5), (3400, 0),
    ];

    /// <summary>Rough state of charge from a cell's voltage, by linear steps between the points of a typical curve.</summary>
    public static int VoltageToPercent(int millivolts)
    {
        if (millivolts >= Curve[0].Millivolts) return 100;
        for (int i = 1; i < Curve.Length; i++)
        {
            var (hiMv, hiPct) = Curve[i - 1];
            var (loMv, loPct) = Curve[i];
            if (millivolts >= loMv)
                return (int)Math.Round(loPct + (double)(millivolts - loMv) / (hiMv - loMv) * (hiPct - loPct));
        }
        return 0;
    }

    /// <summary>DEVICE_NAME (0x0005) function 1 chunk: the characters up to the first zero.</summary>
    public static string NameChunk(ReadOnlySpan<byte> payload, int wanted)
    {
        int n = payload.IndexOf((byte)0);
        if (n < 0) n = payload.Length;
        n = Math.Min(n, Math.Max(0, wanted));
        var chars = new char[n];
        for (int i = 0; i < n; i++) chars[i] = payload[i] is >= 0x20 and < 0x7F ? (char)payload[i] : '?';
        return new string(chars);
    }
}
