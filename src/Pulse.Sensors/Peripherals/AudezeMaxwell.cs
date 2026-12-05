namespace Pulse.Sensors.Peripherals;

/// <summary>
/// The control channel of Audeze Maxwell headsets' USB dongles (Maxwell, Maxwell 2): building
/// the battery request and reading the replies. Pure (no I/O). The layout is documented by the
/// HeadsetControl project (lib/devices/audeze_maxwell_device.hpp); this is an independent
/// implementation of it.
/// <para>
/// Reports are 62 bytes: output report 0x06 carries a request, input report 0x07 is asked for
/// (GET_REPORT) every 50 ms. Both are [report id, fragment length, route 0x80 (to the headset),
/// fragment...]; length 0 means nothing new. The fragments form a stream of messages
/// [05, type, body length (2 bytes, low first), body...], type 5A request, 5B response,
/// 5C notification, 5D result. The battery: request body D6 0C 00, response 5B D6 0C status,
/// result 5D D6 0C 00 00 percent. A switched-off headset does not answer.
/// </para>
/// </summary>
internal static class AudezeMaxwell
{
    public const ushort VendorId = 0x3329;
    public const int ReportLength = 62;
    public const byte OutputReport = 0x06;
    public const byte InputReport = 0x07;
    public const byte RouteHeadset = 0x80;
    public const int FragmentOffset = 3;
    public const int MaxFragment = ReportLength - FragmentOffset;

    public const byte Marker = 0x05;
    public const byte Request = 0x5A;
    public const byte Response = 0x5B;
    public const byte Notification = 0x5C;
    public const byte Result = 0x5D;
    private const int HeaderLength = 4;
    private const int MaxMessage = 1024;

    private static readonly byte[] BatteryCommand = [0xD6, 0x0C];

    /// <summary>The model of a dongle's USB product id; null for other Audeze devices.</summary>
    public static string? Model(int productId) => productId switch
    {
        0x4B19 or 0x4B18 or 0x4B1E => "Maxwell",
        0x4B29 or 0x4B28 or 0x4BA9 => "Maxwell 2",
        _ => null,
    };

    /// <summary>The control collection: vendor usage page FF13, 62-byte reports both ways.</summary>
    public static bool IsControl(ushort usagePage, int inputLength, int outputLength) =>
        usagePage == 0xFF13 && inputLength == ReportLength && outputLength == ReportLength;

    /// <summary>The output report that asks for the battery level.</summary>
    public static byte[] BatteryRequest()
    {
        byte[] body = [.. BatteryCommand, 0x00];
        var report = new byte[ReportLength];
        report[0] = OutputReport;
        report[1] = (byte)(HeaderLength + body.Length);
        report[2] = RouteHeadset;
        report[3] = Marker;
        report[4] = Request;
        report[5] = (byte)body.Length;
        report[6] = 0;
        body.CopyTo(report, 7);
        return report;
    }

    /// <summary>The new bytes an input report carries (empty when there are none).</summary>
    public static ReadOnlySpan<byte> Fragment(ReadOnlySpan<byte> report)
    {
        if (report.Length < FragmentOffset || report[0] != InputReport) return [];
        int length = report[1];
        if (length == 0 || length > MaxFragment || FragmentOffset + length > report.Length) return [];
        return report.Slice(FragmentOffset, length);
    }

    /// <summary>The battery percentage, if <paramref name="message"/> is the battery result.</summary>
    public static int? BatteryPercent(ReadOnlySpan<byte> message) =>
        message.Length > 8 && message[1] == Result && IsBattery(message) ? Math.Min((int)message[8], 100) : null;

    /// <summary>The headset turned the battery request down (a response with a status other than 0).</summary>
    public static bool BatteryRefused(ReadOnlySpan<byte> message) =>
        message.Length > 6 && message[1] == Response && IsBattery(message) && message[6] != 0;

    private static bool IsBattery(ReadOnlySpan<byte> message) =>
        message[0] == Marker && message[HeaderLength] == BatteryCommand[0] && message[HeaderLength + 1] == BatteryCommand[1];

    /// <summary>Joins the fragments of the input reports into whole messages. One request's worth; not thread safe.</summary>
    public sealed class MessageStream
    {
        private readonly List<byte> _bytes = [];

        public void Add(ReadOnlySpan<byte> report)
        {
            var fragment = Fragment(report);
            foreach (byte b in fragment) _bytes.Add(b);
            if (_bytes.Count > 4 * MaxMessage) _bytes.RemoveRange(0, _bytes.Count - MaxMessage); // never grows without bound
        }

        /// <summary>The next whole message, or null until more bytes come. Bytes that cannot start one are dropped.</summary>
        public byte[]? Next()
        {
            while (_bytes.Count > 0)
            {
                if (_bytes[0] != Marker)
                {
                    _bytes.RemoveAt(0);
                    continue;
                }
                if (_bytes.Count < HeaderLength) return null;
                int size = HeaderLength + (_bytes[2] | (_bytes[3] << 8));
                if (size > MaxMessage)
                {
                    _bytes.RemoveAt(0);
                    continue;
                }
                if (_bytes.Count < size) return null;
                var message = _bytes.GetRange(0, size).ToArray();
                _bytes.RemoveRange(0, size);
                return message;
            }
            return null;
        }
    }
}
