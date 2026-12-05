using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Pulse.Core.Home;

namespace Pulse.Core.Tests.Home;

/// <summary>What a client sent in its CONNECT.</summary>
internal sealed record ConnectInfo(string ClientId, string? Username, string? Password, ushort KeepAlive, MqttMessage? Will);

/// <summary>
/// A tiny MQTT 3.1.1 broker on 127.0.0.1 for the tests: QoS 0, retained messages, wildcards,
/// wills, PINGREQ, and a way to cut every connection as a network failure would.
/// </summary>
internal sealed class FakeBroker : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<string, byte[]> _retained = new();
    private readonly List<Connection> _connections = [];
    private readonly object _gate = new();
    private int _pings;

    public FakeBroker()
    {
        _listener.Start();
        _ = AcceptLoopAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>When set, a CONNECT with another password gets return code 4.</summary>
    public string? Password { get; init; }

    public ConcurrentQueue<ConnectInfo> Connects { get; } = new();

    /// <summary>Every PUBLISH a client sent, in order.</summary>
    public ConcurrentQueue<MqttMessage> Published { get; } = new();

    public int Pings => Volatile.Read(ref _pings);

    public string? RetainedText(string topic) => _retained.TryGetValue(topic, out var p) ? Encoding.UTF8.GetString(p) : null;

    public IReadOnlyCollection<string> RetainedTopics => _retained.Keys.ToList();

    public void Retain(string topic, string text) => _retained[topic] = Encoding.UTF8.GetBytes(text);

    /// <summary>Closes every client connection from this side without a word (wills get published).</summary>
    public void DropAll()
    {
        List<Connection> all;
        lock (_gate) all = [.. _connections];
        foreach (var c in all) c.Tcp.Client.Close(0);
    }

    /// <summary>Cuts one client's connection (by client id) without a word.</summary>
    public void Drop(string clientId)
    {
        List<Connection> matching;
        lock (_gate) matching = _connections.Where(c => c.ClientId == clientId).ToList();
        foreach (var c in matching) c.Tcp.Client.Close(0);
    }

    public int ConnectionCount { get { lock (_gate) return _connections.Count; } }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        DropAll();
        await Task.Delay(50);
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var tcp = await _listener.AcceptTcpClientAsync(_cts.Token);
                _ = ServeAsync(tcp);
            }
        }
        catch (Exception) { /* stopped */ }
    }

    private async Task ServeAsync(TcpClient tcp)
    {
        var connection = new Connection(tcp);
        bool clean = false;
        try
        {
            var stream = tcp.GetStream();
            var first = await MqttPacket.ReadAsync(stream, _cts.Token);
            if (first.Type != MqttPacketType.Connect) return;
            var info = ParseConnect(first.Body);
            Connects.Enqueue(info);
            if (Password is not null && info.Password != Password)
            {
                await stream.WriteAsync(new byte[] { 0x20, 0x02, 0x00, 0x04 });
                clean = true;
                return;
            }
            connection.Will = info.Will;
            connection.ClientId = info.ClientId;
            lock (_gate) _connections.Add(connection);
            await connection.SendAsync([0x20, 0x02, 0x00, 0x00]);
            while (true)
            {
                var frame = await MqttPacket.ReadAsync(stream, _cts.Token);
                switch (frame.Type)
                {
                    case MqttPacketType.Subscribe:
                        await OnSubscribeAsync(connection, frame.Body);
                        break;
                    case MqttPacketType.Publish:
                        var message = MqttPacket.ParsePublish(frame, out _, out _);
                        Published.Enqueue(message);
                        await RouteAsync(message);
                        break;
                    case MqttPacketType.PingReq:
                        Interlocked.Increment(ref _pings);
                        await connection.SendAsync([0xD0, 0x00]);
                        break;
                    case MqttPacketType.Disconnect:
                        clean = true;
                        return;
                }
            }
        }
        catch (Exception) { /* connection gone */ }
        finally
        {
            lock (_gate) _connections.Remove(connection);
            tcp.Dispose();
            if (!clean && connection.Will is { } will && !_cts.IsCancellationRequested) await RouteAsync(will);
        }
    }

    private async Task OnSubscribeAsync(Connection connection, byte[] body)
    {
        ushort id = BinaryPrimitives.ReadUInt16BigEndian(body);
        var filters = new List<string>();
        int at = 2;
        while (at < body.Length)
        {
            int length = BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(at));
            filters.Add(Encoding.UTF8.GetString(body, at + 2, length));
            at += 2 + length + 1; // + requested QoS
        }
        lock (connection.Filters) connection.Filters.AddRange(filters);
        var ack = new List<byte> { 0x90, (byte)(2 + filters.Count), (byte)(id >> 8), (byte)id };
        ack.AddRange(filters.Select(_ => (byte)0));
        await connection.SendAsync([.. ack]);
        foreach (var (topic, payload) in _retained.ToArray())
            if (filters.Any(f => MqttTopic.Matches(f, topic)))
                await connection.SendAsync(MqttPacket.Publish(topic, payload, retain: true));
    }

    private async Task RouteAsync(MqttMessage message)
    {
        if (message.Retain)
        {
            if (message.Payload.Length == 0) _retained.TryRemove(message.Topic, out _);
            else _retained[message.Topic] = message.Payload;
        }
        List<Connection> all;
        lock (_gate) all = [.. _connections];
        foreach (var c in all)
        {
            bool wants;
            lock (c.Filters) wants = c.Filters.Any(f => MqttTopic.Matches(f, message.Topic));
            if (!wants) continue;
            try { await c.SendAsync(MqttPacket.Publish(message.Topic, message.Payload, retain: false)); }
            catch (Exception) { /* that one is gone */ }
        }
    }

    private static ConnectInfo ParseConnect(byte[] b)
    {
        int at = 0;
        string Str()
        {
            int length = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(at));
            string s = Encoding.UTF8.GetString(b, at + 2, length);
            at += 2 + length;
            return s;
        }
        byte[] Bytes()
        {
            int length = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(at));
            var s = b[(at + 2)..(at + 2 + length)];
            at += 2 + length;
            return s;
        }
        if (Str() != "MQTT" || b[at] != 4) throw new InvalidDataException("not MQTT 3.1.1");
        byte flags = b[at + 1];
        ushort keepAlive = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(at + 2));
        at += 4;
        string clientId = Str();
        MqttMessage? will = null;
        if ((flags & 0x04) != 0)
        {
            string topic = Str();
            will = new MqttMessage(topic, Bytes(), (flags & 0x20) != 0);
        }
        string? user = (flags & 0x80) != 0 ? Str() : null;
        string? password = (flags & 0x40) != 0 ? Str() : null;
        return new ConnectInfo(clientId, user, password, keepAlive, will);
    }

    private sealed class Connection(TcpClient tcp)
    {
        private readonly SemaphoreSlim _write = new(1, 1);
        public TcpClient Tcp { get; } = tcp;
        public List<string> Filters { get; } = [];
        public MqttMessage? Will { get; set; }
        public string ClientId { get; set; } = "";

        public async Task SendAsync(byte[] packet)
        {
            await _write.WaitAsync();
            try { await Tcp.GetStream().WriteAsync(packet); }
            finally { _write.Release(); }
        }
    }
}

internal static class Wait
{
    /// <summary>Polls until the condition holds; fails the test after the timeout.</summary>
    public static async Task Until(Func<bool> condition, string what, int timeoutMs = 5000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > until) Assert.Fail($"timed out waiting for: {what}");
            await Task.Delay(20);
        }
    }
}
