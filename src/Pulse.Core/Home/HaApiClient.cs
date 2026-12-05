using System.Buffers;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Pulse.Core.Home;

/// <summary>Home Assistant refused the token, or answered a command with an error.</summary>
public sealed class HaApiException(string message, bool authFailed = false, string? code = null) : Exception(message)
{
    /// <summary>The token was refused (auth_invalid): retrying with the same one is pointless.</summary>
    public bool AuthFailed { get; } = authFailed;

    /// <summary>Home Assistant's error code (not_found, unauthorized, …), when it sent one.</summary>
    public string? Code { get; } = code;
}

/// <summary>
/// One connection to Home Assistant's WebSocket API (/api/websocket), authenticated with a
/// long-lived access token: commands with their results, and subscriptions with their events.
/// Results and events are handled on the connection's reader task; event handlers must be quick.
/// A dead connection is noticed by a ping every 30 seconds. Thread-safe.
/// </summary>
public sealed class HaApiClient : IAsyncDisposable
{
    /// <summary>The largest message accepted (get_states of a big installation is a few MB).</summary>
    public const int MaxMessageBytes = 64 * 1024 * 1024;

    private static readonly TimeSpan PingEvery = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(15);

    private readonly WebSocket _socket;
    private readonly SemaphoreSlim _send = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly ConcurrentDictionary<int, Action<JsonElement>> _subscriptions = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<string> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _nextId;
    private int _closed;

    private HaApiClient(WebSocket socket, string version)
    {
        _socket = socket;
        HaVersion = version;
    }

    /// <summary>Home Assistant's version, as it said when the connection opened.</summary>
    public string HaVersion { get; }

    /// <summary>Completes (with the reason) when the connection is gone.</summary>
    public Task<string> Completion => _done.Task;

    public bool IsConnected => Volatile.Read(ref _closed) == 0;

    /// <summary>
    /// The WebSocket address for Home Assistant's address as the user knows it
    /// ("http://homeassistant.local:8123", with or without a trailing slash or path).
    /// </summary>
    public static Uri WebSocketUri(string url)
    {
        var text = url.Trim();
        if (!text.Contains("://", StringComparison.Ordinal)) text = "http://" + text;
        var u = new Uri(text);
        string scheme = u.Scheme switch
        {
            "https" or "wss" => "wss",
            "http" or "ws" => "ws",
            _ => throw new ArgumentException($"not an http(s) address: {url}", nameof(url)),
        };
        string path = u.AbsolutePath.TrimEnd('/');
        if (path.EndsWith("/api/websocket", StringComparison.OrdinalIgnoreCase)) path = path[..^"/api/websocket".Length];
        return new UriBuilder(scheme, u.Host, u.Port, path + "/api/websocket").Uri;
    }

    /// <summary>Connects and authenticates; throws <see cref="HaApiException"/> (AuthFailed) for a refused token.</summary>
    public static async Task<HaApiClient> ConnectAsync(Uri uri, string token, TimeSpan timeout, CancellationToken ct)
    {
        var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            await socket.ConnectAsync(uri, limit.Token).ConfigureAwait(false);
            return await HandshakeAsync(socket, token, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            socket.Abort();
            socket.Dispose();
            throw new TimeoutException($"Home Assistant did not answer in {timeout.TotalSeconds:0} s");
        }
        catch
        {
            socket.Abort();
            socket.Dispose();
            throw;
        }
    }

    /// <summary>The auth exchange on an open socket (also used by the tests' server side).</summary>
    internal static async Task<HaApiClient> HandshakeAsync(WebSocket socket, string token, CancellationToken ct)
    {
        using var first = await ReceiveAsync(socket, ct).ConfigureAwait(false)
                          ?? throw new IOException("Home Assistant closed the connection");
        if (Type(first.RootElement) != "auth_required") throw new IOException($"unexpected first message: {Type(first.RootElement)}");
        string version = first.RootElement.TryGetProperty("ha_version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "?";

        await SendRawAsync(socket, Write(w =>
        {
            w.WriteString("type", "auth");
            w.WriteString("access_token", token);
        }), ct).ConfigureAwait(false);

        using var reply = await ReceiveAsync(socket, ct).ConfigureAwait(false)
                          ?? throw new IOException("Home Assistant closed the connection");
        switch (Type(reply.RootElement))
        {
            case "auth_ok":
                var client = new HaApiClient(socket, version);
                client.Start();
                return client;
            case "auth_invalid":
                string message = reply.RootElement.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
                throw new HaApiException(message.Length > 0 ? message : "invalid access token", authFailed: true);
            default:
                throw new IOException($"unexpected answer to auth: {Type(reply.RootElement)}");
        }
    }

    /// <summary>
    /// Sends a command (its "type" and the fields <paramref name="fields"/> writes) and returns its
    /// result. Throws <see cref="HaApiException"/> when Home Assistant reports an error.
    /// </summary>
    public async Task<JsonElement> CommandAsync(string type, Action<Utf8JsonWriter>? fields = null, CancellationToken ct = default)
    {
        int id = Interlocked.Increment(ref _nextId);
        var reply = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = reply;
        try
        {
            await SendAsync(id, type, fields, ct).ConfigureAwait(false);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
            limit.CancelAfter(ReplyTimeout);
            try { return await reply.Task.WaitAsync(limit.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                if (!IsConnected) throw new IOException("the connection to Home Assistant closed");
                throw new TimeoutException($"Home Assistant did not answer '{type}'");
            }
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    /// <summary>
    /// Subscribes (subscribe_entities, subscribe_events, …): <paramref name="onEvent"/> gets each
    /// event's "event" object. Returns the subscription id (for <see cref="UnsubscribeAsync"/>).
    /// </summary>
    public async Task<int> SubscribeAsync(string type, Action<Utf8JsonWriter>? fields, Action<JsonElement> onEvent, CancellationToken ct = default)
    {
        int id = Interlocked.Increment(ref _nextId);
        var reply = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        // The handler first: the first event can follow the result at once.
        _subscriptions[id] = onEvent;
        _pending[id] = reply;
        try
        {
            await SendAsync(id, type, fields, ct).ConfigureAwait(false);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
            limit.CancelAfter(ReplyTimeout);
            await reply.Task.WaitAsync(limit.Token).ConfigureAwait(false);
            return id;
        }
        catch
        {
            _subscriptions.TryRemove(id, out _);
            throw;
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    public async Task UnsubscribeAsync(int subscription, CancellationToken ct = default)
    {
        _subscriptions.TryRemove(subscription, out _);
        await CommandAsync("unsubscribe_events", w => w.WriteNumber("subscription", subscription), ct).ConfigureAwait(false);
    }

    /// <summary>Closes the connection (politely if it still works).</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0)
        {
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                if (_socket.State == WebSocketState.Open)
                    await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", limit.Token).ConfigureAwait(false);
            }
            catch (Exception) { /* closing anyway */ }
            Finish("closed by Pulse");
        }
    }

    // ---- internals ----------------------------------------------------------------------------

    private void Start()
    {
        _ = Task.Run(ReadLoopAsync);
        _ = Task.Run(PingLoopAsync);
    }

    private async Task SendAsync(int id, string type, Action<Utf8JsonWriter>? fields, CancellationToken ct)
    {
        if (!IsConnected) throw new IOException("the connection to Home Assistant is closed");
        var bytes = Write(w =>
        {
            w.WriteNumber("id", id);
            w.WriteString("type", type);
            fields?.Invoke(w);
        });
        await _send.WaitAsync(ct).ConfigureAwait(false);
        try { await SendRawAsync(_socket, bytes, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or InvalidOperationException)
        {
            Finish($"sending failed ({ex.Message})");
            throw new IOException("the connection to Home Assistant closed", ex);
        }
        finally
        {
            _send.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        string reason = "closed by Home Assistant";
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                using var doc = await ReceiveAsync(_socket, _cts.Token).ConfigureAwait(false);
                if (doc is null) break;
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in root.EnumerateArray()) Dispatch(item);
                }
                else Dispatch(root);
            }
        }
        catch (OperationCanceledException) { reason = "closed by Pulse"; }
        catch (Exception ex) { reason = ex.Message; }
        Finish(reason);
    }

    private void Dispatch(JsonElement message)
    {
        if (!message.TryGetProperty("id", out var idProp) || !idProp.TryGetInt32(out int id)) return;
        switch (Type(message))
        {
            case "result":
                if (!_pending.TryGetValue(id, out var waiter)) return;
                if (message.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True)
                    waiter.TrySetResult(message.TryGetProperty("result", out var result) ? result.Clone() : default);
                else
                {
                    string code = "", text = "command failed";
                    if (message.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
                    {
                        if (error.TryGetProperty("code", out var c)) code = c.ToString();
                        if (error.TryGetProperty("message", out var m)) text = m.ToString();
                    }
                    waiter.TrySetException(new HaApiException(text, code: code));
                }
                break;
            case "pong":
                if (_pending.TryGetValue(id, out var ping)) ping.TrySetResult(default);
                break;
            case "event":
                if (_subscriptions.TryGetValue(id, out var handler) && message.TryGetProperty("event", out var ev))
                {
                    try { handler(ev); }
                    catch (Exception ex) { Log.Error("Home Assistant API: an event handler failed", ex); }
                }
                break;
        }
    }

    private async Task PingLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                await Task.Delay(PingEvery, _cts.Token).ConfigureAwait(false);
                try { await CommandAsync("ping", ct: _cts.Token).ConfigureAwait(false); }
                catch (Exception ex) when (ex is TimeoutException or IOException)
                {
                    Finish("no answer to ping");
                    return;
                }
            }
        }
        catch (OperationCanceledException) { /* closed */ }
    }

    private void Finish(string reason)
    {
        Interlocked.Exchange(ref _closed, 1);
        if (!_done.TrySetResult(reason)) return;
        _cts.Cancel();
        try { _socket.Abort(); } catch (Exception) { /* gone */ }
        _socket.Dispose();
        foreach (var waiter in _pending.Values) waiter.TrySetException(new IOException("the connection to Home Assistant closed"));
    }

    private static string Type(JsonElement message) =>
        message.ValueKind == JsonValueKind.Object && message.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";

    internal static byte[] Write(Action<Utf8JsonWriter> body)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            body(w);
            w.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    internal static Task SendRawAsync(WebSocket socket, byte[] bytes, CancellationToken ct) =>
        socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, endOfMessage: true, ct);

    /// <summary>One whole text message as JSON, or null when the other side closed.</summary>
    internal static async Task<JsonDocument?> ReceiveAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            using var message = new MemoryStream();
            while (true)
            {
                var r = await socket.ReceiveAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
                if (r.MessageType == WebSocketMessageType.Close) return null;
                message.Write(buffer, 0, r.Count);
                if (message.Length > MaxMessageBytes) throw new IOException("message too large");
                if (r.EndOfMessage) break;
            }
            message.Position = 0;
            return await JsonDocument.ParseAsync(message, cancellationToken: ct).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    internal static string Text(byte[] bytes) => Encoding.UTF8.GetString(bytes);
}
