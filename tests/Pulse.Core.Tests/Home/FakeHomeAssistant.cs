using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pulse.Core.Tests.Home;

/// <summary>A service call the fake received.</summary>
internal sealed record FakeCall(string Domain, string Service, string EntityId, double? Temperature);

/// <summary>
/// A tiny Home Assistant WebSocket API on 127.0.0.1 for the tests: auth, ping, get_states,
/// subscribe_entities (compressed states, changes pushed), call_service (switches change their
/// state), the area / device / entity registries, and a way to cut every connection.
/// </summary>
internal sealed class FakeHomeAssistant : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, JsonObject> _states = new(StringComparer.Ordinal);
    private readonly List<Connection> _connections = [];
    private int _accepted;

    public FakeHomeAssistant()
    {
        _listener.Start();
        _ = AcceptLoopAsync();
    }

    public string Token { get; init; } = "test-token";

    public string Url => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

    public ConcurrentQueue<FakeCall> Calls { get; } = new();

    /// <summary>Connections that passed auth, all time.</summary>
    public int Accepted => Volatile.Read(ref _accepted);

    public List<JsonObject> Areas { get; } = [];
    public List<JsonObject> Devices { get; } = [];
    public List<JsonObject> Registry { get; } = [];

    /// <summary>Sets (or adds) an entity's state and pushes the change to the subscribers.</summary>
    public void Set(string entityId, string state, object? attributes = null)
    {
        var attrs = attributes is null ? new JsonObject() : JsonSerializer.SerializeToNode(attributes)!.AsObject();
        bool existed;
        lock (_gate)
        {
            existed = _states.ContainsKey(entityId);
            _states[entityId] = new JsonObject
            {
                ["entity_id"] = entityId,
                ["state"] = state,
                ["attributes"] = attrs,
                ["last_changed"] = "2026-12-05T18:00:00+00:00",
            };
        }
        var compressed = new JsonObject { ["s"] = state, ["a"] = attrs.DeepClone(), ["lc"] = 1764957600.0 };
        Push(entityId, existed
            ? new JsonObject { ["c"] = new JsonObject { [entityId] = new JsonObject { ["+"] = compressed } } }
            : new JsonObject { ["a"] = new JsonObject { [entityId] = compressed } });
    }

    public void Remove(string entityId)
    {
        lock (_gate) _states.Remove(entityId);
        Push(entityId, new JsonObject { ["r"] = new JsonArray(entityId) });
    }

    /// <summary>Cuts every connection without a word.</summary>
    public void DropAll()
    {
        List<Connection> all;
        lock (_gate) all = [.. _connections];
        foreach (var c in all)
        {
            try { c.Tcp.Client?.Close(0); }
            catch (Exception) { /* closing already */ }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        DropAll();
        await Task.Delay(50);
    }

    // ---- the server -----------------------------------------------------------------------------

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
        try
        {
            var stream = tcp.GetStream();
            if (!await HandshakeAsync(stream)) return;
            using var socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = Timeout.InfiniteTimeSpan });
            connection.Socket = socket;
            await connection.SendAsync(new JsonObject { ["type"] = "auth_required", ["ha_version"] = "2026.11.0" });
            var auth = await ReceiveAsync(socket);
            if (auth?["type"]?.GetValue<string>() != "auth" || auth["access_token"]?.GetValue<string>() != Token)
            {
                await connection.SendAsync(new JsonObject { ["type"] = "auth_invalid", ["message"] = "Invalid access token or password" });
                return;
            }
            await connection.SendAsync(new JsonObject { ["type"] = "auth_ok", ["ha_version"] = "2026.11.0" });
            Interlocked.Increment(ref _accepted);
            lock (_gate) _connections.Add(connection);
            while (await ReceiveAsync(socket) is { } message) await HandleAsync(connection, message);
        }
        catch (Exception) { /* connection gone */ }
        finally
        {
            lock (_gate) _connections.Remove(connection);
            tcp.Dispose();
        }
    }

    private async Task HandleAsync(Connection c, JsonObject m)
    {
        int id = m["id"]!.GetValue<int>();
        string type = m["type"]!.GetValue<string>();
        switch (type)
        {
            case "ping":
                await c.SendAsync(new JsonObject { ["id"] = id, ["type"] = "pong" });
                break;
            case "get_states":
                JsonArray all;
                lock (_gate) all = new JsonArray([.. _states.Values.Select(s => (JsonNode)s.DeepClone())]);
                await c.SendAsync(Result(id, all));
                break;
            case "subscribe_entities":
                var ids = m["entity_ids"]!.AsArray().Select(n => n!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
                lock (c.Subscriptions) c.Subscriptions[id] = ids;
                await c.SendAsync(Result(id, null));
                var added = new JsonObject();
                lock (_gate)
                    foreach (var eid in ids)
                        if (_states.TryGetValue(eid, out var s))
                            added[eid] = new JsonObject { ["s"] = s["state"]!.DeepClone(), ["a"] = s["attributes"]!.DeepClone(), ["lc"] = 1764957600.0 };
                await c.SendAsync(new JsonObject { ["id"] = id, ["type"] = "event", ["event"] = new JsonObject { ["a"] = added } });
                break;
            case "unsubscribe_events":
                lock (c.Subscriptions) c.Subscriptions.Remove(m["subscription"]!.GetValue<int>());
                await c.SendAsync(Result(id, null));
                break;
            case "call_service":
                string domain = m["domain"]!.GetValue<string>(), service = m["service"]!.GetValue<string>();
                string entity = m["target"]!["entity_id"]!.GetValue<string>();
                double? temperature = m["service_data"]?["temperature"]?.GetValue<double>();
                Calls.Enqueue(new FakeCall(domain, service, entity, temperature));
                string? current;
                lock (_gate) current = _states.TryGetValue(entity, out var st) ? st["state"]!.GetValue<string>() : null;
                if (current is null)
                {
                    await c.SendAsync(Error(id, "not_found", $"Entity {entity} not found"));
                    break;
                }
                await c.SendAsync(Result(id, new JsonObject { ["context"] = new JsonObject { ["id"] = "ctx" } }));
                string? next = service switch
                {
                    "toggle" => current == "on" ? "off" : "on",
                    "turn_on" => "on",
                    "turn_off" => "off",
                    "open_cover" => "open",
                    "close_cover" => "closed",
                    _ => null,
                };
                if (next is not null) Set(entity, next);
                break;
            case "config/area_registry/list":
                await c.SendAsync(Result(id, new JsonArray([.. Areas.Select(a => (JsonNode)a.DeepClone())])));
                break;
            case "config/device_registry/list":
                await c.SendAsync(Result(id, new JsonArray([.. Devices.Select(a => (JsonNode)a.DeepClone())])));
                break;
            case "config/entity_registry/list_for_display":
                await c.SendAsync(Result(id, new JsonObject
                {
                    ["entity_categories"] = new JsonObject { ["0"] = "config", ["1"] = "diagnostic" },
                    ["entities"] = new JsonArray([.. Registry.Select(a => (JsonNode)a.DeepClone())]),
                }));
                break;
            default:
                await c.SendAsync(Error(id, "unknown_command", "Unknown command."));
                break;
        }
    }

    private void Push(string entityId, JsonObject ev)
    {
        List<Connection> all;
        lock (_gate) all = [.. _connections];
        foreach (var c in all)
        {
            List<int> subs;
            lock (c.Subscriptions) subs = c.Subscriptions.Where(p => p.Value.Contains(entityId)).Select(p => p.Key).ToList();
            foreach (int sub in subs)
                _ = c.SendAsync(new JsonObject { ["id"] = sub, ["type"] = "event", ["event"] = ev.DeepClone() });
        }
    }

    private static JsonObject Result(int id, JsonNode? result) =>
        new() { ["id"] = id, ["type"] = "result", ["success"] = true, ["result"] = result };

    private static JsonObject Error(int id, string code, string message) =>
        new() { ["id"] = id, ["type"] = "result", ["success"] = false, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };

    /// <summary>The HTTP upgrade: reads the request, answers 101 with the accept key.</summary>
    private static async Task<bool> HandshakeAsync(NetworkStream stream)
    {
        var request = new StringBuilder();
        var one = new byte[1];
        while (!request.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            if (await stream.ReadAsync(one) == 0) return false;
            request.Append((char)one[0]);
        }
        string? key = request.ToString().Split("\r\n")
            .Select(l => l.Split(':', 2))
            .Where(p => p.Length == 2 && p[0].Trim().Equals("Sec-WebSocket-Key", StringComparison.OrdinalIgnoreCase))
            .Select(p => p[1].Trim()).FirstOrDefault();
        if (key is null) return false;
        string accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        var response = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
                       $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(response));
        return true;
    }

    private static async Task<JsonObject?> ReceiveAsync(WebSocket socket)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var r = await socket.ReceiveAsync(buffer, CancellationToken.None);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            message.Write(buffer, 0, r.Count);
            if (r.EndOfMessage) break;
        }
        return JsonNode.Parse(message.ToArray())?.AsObject();
    }

    private sealed class Connection(TcpClient tcp)
    {
        private readonly SemaphoreSlim _write = new(1, 1);
        public TcpClient Tcp { get; } = tcp;
        public WebSocket? Socket { get; set; }
        public Dictionary<int, HashSet<string>> Subscriptions { get; } = [];

        public async Task SendAsync(JsonObject message)
        {
            var bytes = Encoding.UTF8.GetBytes(message.ToJsonString());
            await _write.WaitAsync();
            try { await Socket!.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
            catch (Exception) { /* gone */ }
            finally { _write.Release(); }
        }
    }
}
