using System.Buffers.Binary;
using System.Text;

namespace Pulse.Core.Home;

/// <summary>MQTT 3.1.1 control packet types (the high nibble of the first byte).</summary>
public enum MqttPacketType : byte
{
    Connect = 1, ConnAck = 2, Publish = 3, PubAck = 4, PubRec = 5, PubRel = 6, PubComp = 7,
    Subscribe = 8, SubAck = 9, Unsubscribe = 10, UnsubAck = 11, PingReq = 12, PingResp = 13, Disconnect = 14,
}

/// <summary>One packet as read from the wire: its type, the flags of the first byte, and the rest.</summary>
public readonly record struct MqttFrame(MqttPacketType Type, byte Flags, byte[] Body);

/// <summary>An application message: received from the broker or sent to it.</summary>
public sealed record MqttMessage(string Topic, byte[] Payload, bool Retain)
{
    public string Text => Encoding.UTF8.GetString(Payload);

    public static MqttMessage Of(string topic, string text, bool retain) => new(topic, Encoding.UTF8.GetBytes(text), retain);
}

/// <summary>A broker refused the connection or broke the protocol; <see cref="Code"/> is the CONNACK return code.</summary>
public sealed class MqttException(string message, int? code = null) : Exception(message)
{
    public int? Code { get; } = code;

    /// <summary>The broker said the user name or password is wrong, or the user may not connect.</summary>
    public bool BadCredentials => Code is 4 or 5;
}

/// <summary>
/// Encoding and decoding of the MQTT 3.1.1 packets a client needs (QoS 0 and 1). Pure: no I/O
/// except <see cref="ReadAsync"/>, which reads one packet from a stream.
/// </summary>
public static class MqttPacket
{
    /// <summary>Larger packets end the connection (Pulse expects small JSON messages).</summary>
    public const int MaxPacketSize = 1 << 20;

    public static byte[] Connect(string clientId, string? username, string? password, ushort keepAliveSeconds,
        MqttMessage? will = null, bool cleanSession = true)
    {
        var body = new List<byte>(64);
        AddString(body, "MQTT");
        body.Add(4); // protocol level 3.1.1
        byte flags = 0;
        if (cleanSession) flags |= 0x02;
        if (will is not null) flags |= (byte)(0x04 | (will.Retain ? 0x20 : 0));
        if (!string.IsNullOrEmpty(username))
        {
            flags |= 0x80;
            if (!string.IsNullOrEmpty(password)) flags |= 0x40;
        }
        body.Add(flags);
        body.Add((byte)(keepAliveSeconds >> 8));
        body.Add((byte)keepAliveSeconds);
        AddString(body, clientId);
        if (will is not null)
        {
            AddString(body, will.Topic);
            AddBytes(body, will.Payload);
        }
        if (!string.IsNullOrEmpty(username))
        {
            AddString(body, username);
            if (!string.IsNullOrEmpty(password)) AddString(body, password);
        }
        return Frame(0x10, body);
    }

    public static byte[] Publish(string topic, ReadOnlySpan<byte> payload, bool retain, int qos = 0, ushort packetId = 0)
    {
        if (qos is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(qos), "QoS 0 or 1");
        if (topic.Length == 0 || topic.Contains('+') || topic.Contains('#')) throw new ArgumentException($"not a topic name: '{topic}'", nameof(topic));
        var body = new List<byte>(topic.Length + payload.Length + 4);
        AddString(body, topic);
        if (qos > 0)
        {
            body.Add((byte)(packetId >> 8));
            body.Add((byte)packetId);
        }
        foreach (var b in payload) body.Add(b);
        return Frame((byte)(0x30 | (qos << 1) | (retain ? 1 : 0)), body);
    }

    public static byte[] PubAck(ushort packetId) => [0x40, 0x02, (byte)(packetId >> 8), (byte)packetId];

    /// <summary>Subscribes to the filters with QoS 0.</summary>
    public static byte[] Subscribe(ushort packetId, IReadOnlyList<string> filters)
    {
        if (filters.Count == 0) throw new ArgumentException("no filters", nameof(filters));
        var body = new List<byte> { (byte)(packetId >> 8), (byte)packetId };
        foreach (var filter in filters)
        {
            AddString(body, filter);
            body.Add(0);
        }
        return Frame(0x82, body);
    }

    public static byte[] PingReq() => [0xC0, 0x00];

    public static byte[] Disconnect() => [0xE0, 0x00];

    /// <summary>The CONNACK's return code (0: accepted).</summary>
    public static int ConnAckCode(MqttFrame frame)
    {
        if (frame.Type != MqttPacketType.ConnAck || frame.Body.Length != 2) throw new MqttException($"expected CONNACK, got {frame.Type}");
        return frame.Body[1];
    }

    /// <summary>What a refused connection's return code means, for the log and the settings.</summary>
    public static string ConnAckMeaning(int code) => code switch
    {
        0 => "accepted",
        1 => "unacceptable protocol version",
        2 => "client id rejected",
        3 => "server unavailable",
        4 => "bad user name or password",
        5 => "not authorized",
        _ => $"refused ({code})",
    };

    /// <summary>The packet identifier of a PUBACK, SUBACK or UNSUBACK.</summary>
    public static ushort PacketId(MqttFrame frame) =>
        frame.Body.Length >= 2 ? BinaryPrimitives.ReadUInt16BigEndian(frame.Body) : throw new MqttException($"{frame.Type} without packet id");

    /// <summary>A PUBLISH from the broker; <paramref name="packetId"/> is 0 for QoS 0.</summary>
    public static MqttMessage ParsePublish(MqttFrame frame, out int qos, out ushort packetId)
    {
        if (frame.Type != MqttPacketType.Publish) throw new MqttException($"expected PUBLISH, got {frame.Type}");
        qos = (frame.Flags >> 1) & 3;
        if (qos > 2) throw new MqttException("PUBLISH with QoS 3");
        var body = frame.Body;
        if (body.Length < 2) throw new MqttException("PUBLISH too short");
        int topicLength = BinaryPrimitives.ReadUInt16BigEndian(body);
        int at = 2 + topicLength;
        if (at > body.Length) throw new MqttException("PUBLISH topic longer than the packet");
        string topic = Encoding.UTF8.GetString(body, 2, topicLength);
        packetId = 0;
        if (qos > 0)
        {
            if (at + 2 > body.Length) throw new MqttException("PUBLISH without packet id");
            packetId = BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(at));
            at += 2;
        }
        return new MqttMessage(topic, body[at..], (frame.Flags & 1) != 0);
    }

    /// <summary>
    /// Reads one packet. Throws <see cref="EndOfStreamException"/> when the connection closes
    /// and <see cref="MqttException"/> on a malformed or oversized packet.
    /// </summary>
    public static async Task<MqttFrame> ReadAsync(Stream stream, CancellationToken ct)
    {
        var one = new byte[1];
        await stream.ReadExactlyAsync(one, ct).ConfigureAwait(false);
        byte first = one[0];
        int length = 0, shift = 0;
        while (true)
        {
            await stream.ReadExactlyAsync(one, ct).ConfigureAwait(false);
            length |= (one[0] & 0x7F) << shift;
            if ((one[0] & 0x80) == 0) break;
            shift += 7;
            if (shift > 21) throw new MqttException("remaining length longer than 4 bytes");
        }
        if (length > MaxPacketSize) throw new MqttException($"packet of {length} bytes is too large");
        var body = new byte[length];
        if (length > 0) await stream.ReadExactlyAsync(body, ct).ConfigureAwait(false);
        int type = first >> 4;
        if (type is < 1 or > 14) throw new MqttException($"unknown packet type {type}");
        return new MqttFrame((MqttPacketType)type, (byte)(first & 0x0F), body);
    }

    /// <summary>The variable-length "remaining length" field.</summary>
    public static byte[] EncodeLength(int length)
    {
        if (length is < 0 or > 268_435_455) throw new ArgumentOutOfRangeException(nameof(length));
        var bytes = new List<byte>(4);
        do
        {
            byte b = (byte)(length & 0x7F);
            length >>= 7;
            if (length > 0) b |= 0x80;
            bytes.Add(b);
        } while (length > 0);
        return [.. bytes];
    }

    private static byte[] Frame(byte first, List<byte> body)
    {
        var length = EncodeLength(body.Count);
        var packet = new byte[1 + length.Length + body.Count];
        packet[0] = first;
        length.CopyTo(packet, 1);
        body.CopyTo(packet, 1 + length.Length);
        return packet;
    }

    private static void AddString(List<byte> to, string text) => AddBytes(to, Encoding.UTF8.GetBytes(text));

    private static void AddBytes(List<byte> to, byte[] bytes)
    {
        if (bytes.Length > ushort.MaxValue) throw new ArgumentException("field longer than 65535 bytes");
        to.Add((byte)(bytes.Length >> 8));
        to.Add((byte)bytes.Length);
        to.AddRange(bytes);
    }
}
