using System.Collections.Concurrent;
using System.Net.Sockets;

namespace Pulse.Core.Home;

/// <summary>Where and as whom to connect. <see cref="Will"/> is published by the broker if the connection is lost.</summary>
public sealed record MqttOptions
{
    public required string Host { get; init; }
    public int Port { get; init; } = 1883;
    public required string ClientId { get; init; }
    public string? Username { get; init; }
    public string? Password { get; init; }
    public ushort KeepAliveSeconds { get; init; } = 30;
    public MqttMessage? Will { get; init; }
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan ReplyTimeout { get; init; } = TimeSpan.FromSeconds(10);
}

/// <summary>
/// One connection to an MQTT 3.1.1 broker over TCP: publish (QoS 0), subscribe (QoS 0), keep
/// alive, receive. It does not reconnect: when <see cref="Completion"/> finishes the connection
/// is over (see <see cref="MqttSession"/> for one that comes back). Thread-safe; messages arrive
/// on the reader task, one at a time.
/// </summary>
public sealed class MqttClient : IAsyncDisposable
{
    private readonly TcpClient _tcp;
    private readonly Stream _stream;
    private readonly MqttOptions _options;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<ushort, TaskCompletionSource<MqttFrame>> _pending = new();
    private readonly TaskCompletionSource<string> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _lastSent, _lastReceived;
    private int _nextId;
    private int _closed;

    private MqttClient(TcpClient tcp, Stream stream, MqttOptions options)
    {
        _tcp = tcp;
        _stream = stream;
        _options = options;
        _lastSent = _lastReceived = Environment.TickCount64;
    }

    /// <summary>Raised on the reader task for every message of a subscription.</summary>
    public event Action<MqttMessage>? MessageReceived;

    /// <summary>Finishes when the connection ends, with the reason.</summary>
    public Task<string> Completion => _done.Task;

    public bool IsConnected => Volatile.Read(ref _closed) == 0;

    /// <summary>
    /// Connects and logs in. Throws <see cref="MqttException"/> when the broker refuses (see its
    /// <see cref="MqttException.Code"/>), a <see cref="SocketException"/> when it cannot be reached
    /// and <see cref="TimeoutException"/> when it does not answer in time.
    /// </summary>
    public static async Task<MqttClient> ConnectAsync(MqttOptions options, CancellationToken ct)
    {
        var tcp = new TcpClient { NoDelay = true };
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(options.ConnectTimeout);
            try
            {
                await tcp.ConnectAsync(options.Host, options.Port, timeout.Token).ConfigureAwait(false);
                var stream = tcp.GetStream();
                var connect = MqttPacket.Connect(options.ClientId, options.Username, options.Password, options.KeepAliveSeconds, options.Will);
                await stream.WriteAsync(connect, timeout.Token).ConfigureAwait(false);
                var reply = await MqttPacket.ReadAsync(stream, timeout.Token).ConfigureAwait(false);
                int code = MqttPacket.ConnAckCode(reply);
                if (code != 0) throw new MqttException($"the broker refused the connection: {MqttPacket.ConnAckMeaning(code)}", code);
                var client = new MqttClient(tcp, stream, options);
                client.Start();
                return client;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"no answer from {options.Host}:{options.Port} in {options.ConnectTimeout.TotalSeconds:0} s");
            }
            catch (EndOfStreamException)
            {
                throw new MqttException("the broker closed the connection before answering");
            }
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    public Task PublishAsync(MqttMessage message, CancellationToken ct = default) =>
        WriteAsync(MqttPacket.Publish(message.Topic, message.Payload, message.Retain), ct);

    /// <summary>Subscribes with QoS 0 and waits for the broker's answer.</summary>
    public async Task SubscribeAsync(IReadOnlyList<string> filters, CancellationToken ct = default)
    {
        ushort id = NextId();
        var reply = new TaskCompletionSource<MqttFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = reply;
        try
        {
            await WriteAsync(MqttPacket.Subscribe(id, filters), ct).ConfigureAwait(false);
            var frame = await reply.Task.WaitAsync(_options.ReplyTimeout, ct).ConfigureAwait(false);
            if (frame.Type != MqttPacketType.SubAck) throw new MqttException($"expected SUBACK, got {frame.Type}");
            for (int i = 2; i < frame.Body.Length; i++)
                if (frame.Body[i] == 0x80) throw new MqttException($"the broker refused the subscription to '{filters[Math.Min(i - 2, filters.Count - 1)]}'");
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    /// <summary>Says goodbye (the broker then does not publish the will) and closes.</summary>
    public async Task DisconnectAsync()
    {
        if (!IsConnected) return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await WriteAsync(MqttPacket.Disconnect(), timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException)
        {
            // closing anyway
        }
        Close("disconnected");
    }

    /// <summary>Same as <see cref="DisconnectAsync"/> (the semaphore and token source are left to the GC:
    /// the reader and keep-alive tasks may still be finishing with them).</summary>
    public async ValueTask DisposeAsync() => await DisconnectAsync().ConfigureAwait(false);

    private void Start()
    {
        _ = Task.Run(ReadLoopAsync);
        _ = Task.Run(KeepAliveLoopAsync);
    }

    private ushort NextId()
    {
        int id = Interlocked.Increment(ref _nextId) & 0xFFFF;
        return (ushort)(id == 0 ? Interlocked.Increment(ref _nextId) & 0xFFFF : id);
    }

    private async Task WriteAsync(byte[] packet, CancellationToken ct)
    {
        if (!IsConnected) throw new IOException("not connected: " + (_done.Task.IsCompleted ? _done.Task.Result : "closed"));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        await _write.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(packet, linked.Token).ConfigureAwait(false);
            Volatile.Write(ref _lastSent, Environment.TickCount64);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            Close("write failed: " + ex.Message);
            throw new IOException("the connection is lost", ex);
        }
        finally
        {
            _write.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        string reason = "closed";
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var frame = await MqttPacket.ReadAsync(_stream, _cts.Token).ConfigureAwait(false);
                Volatile.Write(ref _lastReceived, Environment.TickCount64);
                switch (frame.Type)
                {
                    case MqttPacketType.Publish:
                        var message = MqttPacket.ParsePublish(frame, out int qos, out ushort id);
                        if (qos == 1) await WriteAsync(MqttPacket.PubAck(id), _cts.Token).ConfigureAwait(false);
                        else if (qos == 2) throw new MqttException("QoS 2 message (Pulse subscribes with QoS 0)");
                        try { MessageReceived?.Invoke(message); }
                        catch (Exception ex) { Log.Error($"MQTT: handling a message on '{message.Topic}' failed", ex); }
                        break;
                    case MqttPacketType.SubAck or MqttPacketType.PubAck or MqttPacketType.UnsubAck:
                        if (_pending.TryGetValue(MqttPacket.PacketId(frame), out var waiter)) waiter.TrySetResult(frame);
                        break;
                    case MqttPacketType.PingResp:
                        break;
                    default:
                        throw new MqttException($"unexpected {frame.Type} from the broker");
                }
            }
        }
        catch (EndOfStreamException) { reason = "the broker closed the connection"; }
        catch (OperationCanceledException) { reason = "closed"; }
        catch (MqttException ex) { reason = "protocol error: " + ex.Message; }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { reason = "connection lost: " + ex.Message; }
        Close(reason);
    }

    /// <summary>
    /// Sends PINGREQ when nothing went out, or nothing came in, for half the keep-alive time, and
    /// gives up on a broker that sent nothing (not even a PINGRESP) for one and a half times it.
    /// Publishing alone keeps the broker content but gets no answer (QoS 0), so a busy client
    /// must ask too: otherwise it took a quiet broker for a dead one.
    /// </summary>
    private async Task KeepAliveLoopAsync()
    {
        long keepAlive = Math.Max(2, (int)_options.KeepAliveSeconds) * 1000L;
        long lastPing = Environment.TickCount64;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(Math.Clamp(keepAlive / 4, 250, 5000)));
        try
        {
            while (await timer.WaitForNextTickAsync(_cts.Token).ConfigureAwait(false))
            {
                long now = Environment.TickCount64;
                if (now - Volatile.Read(ref _lastReceived) > keepAlive * 3 / 2)
                {
                    Close("no answer from the broker");
                    return;
                }
                bool quietOut = now - Volatile.Read(ref _lastSent) >= keepAlive / 2;
                bool quietIn = now - Volatile.Read(ref _lastReceived) >= keepAlive / 2 && now - lastPing >= keepAlive / 2;
                if (quietOut || quietIn)
                {
                    lastPing = now;
                    try { await WriteAsync(MqttPacket.PingReq(), _cts.Token).ConfigureAwait(false); }
                    catch (IOException) { return; }
                }
            }
        }
        catch (OperationCanceledException) { /* closed */ }
    }

    private void Close(string reason)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        _tcp.Dispose();
        foreach (var waiter in _pending.Values) waiter.TrySetException(new IOException("the connection is lost: " + reason));
        _done.TrySetResult(reason);
    }
}

/// <summary>MQTT topic filters: "+" matches one level, a final "#" any number (also none).</summary>
public static class MqttTopic
{
    public static bool Matches(string filter, string topic)
    {
        var f = filter.Split('/');
        var t = topic.Split('/');
        for (int i = 0; i < f.Length; i++)
        {
            if (f[i] == "#") return i == f.Length - 1;
            if (i >= t.Length) return false;
            if (f[i] != "+" && f[i] != t[i]) return false;
        }
        return f.Length == t.Length;
    }
}
