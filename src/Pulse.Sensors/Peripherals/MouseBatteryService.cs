using System.Text;
using Pulse.Core;

namespace Pulse.Sensors.Peripherals;

/// <summary>
/// Reads the battery of a Logitech wireless mouse over HID++, the protocol of its receiver
/// (LIGHTSPEED, Unifying, Bolt) or its cable, the same way G HUB does, side by side with it.
/// Its own background thread: finds the mouse, reads it every minute and on the battery events
/// it sends, and keeps the last value when it stops answering (asleep or off). Nothing is ever
/// written to the device's settings: only questions are sent.
/// </summary>
public sealed class MouseBatteryService : IBatteryDevice
{
    private const long ReadIntervalMs = 60_000;
    private const long RetryIntervalMs = 30_000;
    private const long ScanIntervalMs = 30_000;
    private const long AfterLinkMs = 1_500;
    private const int ReplyTimeoutMs = 1_000;
    private const int MaxLinks = 8;
    private const int MaxQueued = 64;

    private readonly Thread _thread;
    private readonly ManualResetEvent _stop = new(false);
    private readonly AutoResetEvent _wake = new(false);
    private readonly Dictionary<string, HidPpLink> _links = [];
    private readonly Queue<(HidPpLink Link, byte[] Report)> _queued = new();
    private string _scannedPaths = "";
    private Mouse? _mouse;
    private long _nextScan, _nextRead;
    private volatile bool _refresh;
    private volatile int _linkCount;
    private volatile string _device = "";
    private int _unsolicited;
    private int _requestCount; // the service thread's only
    private volatile BatteryState _state = BatteryState.None;
    private volatile BatteryState? _test;
    private bool _started;
    private bool _disposed;

    public MouseBatteryService()
    {
        _thread = new Thread(Run) { Name = "Pulse.Mouse", IsBackground = true, Priority = ThreadPriority.BelowNormal };
    }

    /// <summary>Raised on the service's thread (or the caller's, for a test value) when the state changes.</summary>
    public event Action<BatteryState>? Changed;

    /// <summary>The state to show: the test value while there is one, else the real one.</summary>
    public BatteryState State => _test ?? _state;

    public void Start()
    {
        if (_started) return;
        _started = true;
        _thread.Start();
    }

    /// <summary>Read the battery now (the panel's button, the control pipe).</summary>
    public void Refresh()
    {
        if (_disposed) return;
        _refresh = true;
        _wake.Set();
    }

    /// <summary>A made-up state to check the looks (control pipe); null: back to the real one.</summary>
    public void SetTest(BatteryState? state)
    {
        _test = state;
        Changed?.Invoke(State);
    }

    public string Describe()
    {
        var s = _state;
        var sb = new StringBuilder("mouse: ");
        if (!s.Known) sb.Append(_linkCount == 0 ? "no Logitech HID++ receiver or device found" : "receiver found, no mouse battery read yet");
        else
        {
            var b = s.Battery!.Value;
            sb.Append($"{s.Name ?? "?"} {b.Percent}%{(b.Estimated ? " (estimated)" : "")}, {b.Charge.ToString().ToLowerInvariant()}, " +
                      $"{(s.Online ? "online" : "not answering (last value)")}, read {s.ReadAt:HH:mm:ss}, {(s.Direct ? "direct" : "through a receiver")}, level {s.Level}");
        }
        if (_device.Length > 0) sb.Append("; device: ").Append(_device);
        sb.Append($"; HID++ interfaces open: {_linkCount}, other reports seen: {Volatile.Read(ref _unsolicited)}");
        if (_test is { } t) sb.Append($"; TEST VALUE SHOWN: {t.Battery?.Percent}% {(t.Online ? "online" : "asleep")} {t.Battery?.Charge}");
        return sb.ToString();
    }

    // ---- the thread --------------------------------------------------------------------------

    private static long Now => Environment.TickCount64;

    private void Run()
    {
        try
        {
            while (!_stop.WaitOne(0))
            {
                Tick();
                Wait();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Mouse battery: stopped", ex);
        }
        finally
        {
            foreach (var link in _links.Values) link.Dispose();
            _links.Clear();
        }
    }

    private void Tick()
    {
        long now = Now;
        if (now >= _nextScan || _links.Values.Any(l => l.Broken))
        {
            Scan();
            _nextScan = Now + ScanIntervalMs;
        }

        if (_refresh)
        {
            _refresh = false;
            _nextRead = 0;
        }

        if (Now >= _nextRead)
        {
            bool ok = _mouse is { } m && !m.Link.Broken && Read(m);
            if (!ok && Find() is { } found)
            {
                if (_mouse is null || _mouse.Link != found.Link || _mouse.Index != found.Index)
                    Log.Info($"Mouse battery: {found.Name} on PID {found.Link.ProductId} " +
                             $"{(found.Index == HidPp.Receiver ? "(direct)" : $"slot {found.Index}")}, battery feature 0x{found.BatteryFeature:X4}");
                _mouse = found;
                _device = $"PID {found.Link.ProductId} slot {(found.Index == HidPp.Receiver ? "FF" : found.Index)}, " +
                          $"battery feature 0x{found.BatteryFeature:X4} at index {found.BatteryIndex}{(found.StateOfCharge ? "" : " (levels only)")}";
                ok = Read(found);
            }
            if (!ok) Publish(_state with { Online = false });
            _nextRead = Now + (ok ? ReadIntervalMs : RetryIntervalMs);
        }

        while (_queued.TryDequeue(out var item)) Handle(item.Link, item.Report);
    }

    /// <summary>Until the next read or scan is due, a report arrives, or someone wakes us.</summary>
    private void Wait()
    {
        // Drain what came in; afterwards each channel has a read pending.
        foreach (var link in _links.Values)
            foreach (var channel in link.Channels)
                while (channel.Next() is { } report) Handle(link, report);
        while (_queued.TryDequeue(out var item)) Handle(item.Link, item.Report);

        long due = Math.Min(_nextRead, _nextScan) - Now;
        if (due <= 0) return;
        var handles = new List<WaitHandle> { _stop, _wake };
        foreach (var link in _links.Values)
            foreach (var channel in link.Channels)
                if (!channel.Broken) handles.Add(channel.ReadEvent);
        WaitHandle.WaitAny([.. handles], (int)Math.Min(due, int.MaxValue));
    }

    /// <summary>Opens the HID++ interfaces that came, closes those that went (only when the device list changed).</summary>
    private void Scan()
    {
        var paths = HidPpLink.LogitechPaths();
        string joined = string.Join('|', paths.Order(StringComparer.OrdinalIgnoreCase));
        bool broken = _links.Values.Any(l => l.Broken);
        if (joined == _scannedPaths && !broken) return;
        _scannedPaths = joined;

        var groups = paths.GroupBy(HidPpLink.InterfaceKey).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var key in _links.Keys.ToList())
        {
            var link = _links[key];
            if (groups.ContainsKey(key) && !link.Broken) continue;
            Log.Info($"Mouse battery: PID {link.ProductId} {(link.Broken ? "stopped answering" : "is gone")}");
            if (_mouse?.Link == link) _mouse = null;
            link.Dispose();
            _links.Remove(key);
        }

        bool added = false;
        foreach (var (key, group) in groups)
        {
            if (_links.ContainsKey(key) || _links.Count >= MaxLinks) continue;
            if (HidPpLink.Open(key, group) is not { } link) continue;
            _links[key] = link;
            added = true;
            Log.Info($"Mouse battery: HID++ interface PID {link.ProductId} opened ({link.Channels.Count} collections)");
        }
        _linkCount = _links.Count;
        // A new receiver or cable: maybe the mouse (again), e.g. plugged in to charge.
        if (added && !_state.Online) _nextRead = 0;
    }

    /// <summary>The first mouse (pointing device) with a battery feature, on any interface.</summary>
    private Mouse? Find()
    {
        foreach (var link in _links.Values)
        {
            if (link.Broken) continue;
            if (link.IsReceiver is null)
            {
                // A receiver answers for itself with HID++ 1.0 (an error to this 2.0 request); a device on its cable with 2.0+.
                var ping = Exchange(link, HidPp.Request(HidPp.Receiver, 0, 1, [0, 0, 0x5A], link.Short is not null));
                if (ping.Kind == ReplyKind.None) continue;
                byte protocol = ping.Kind == ReplyKind.Reply ? ping.Payload[0] : (byte)0;
                int? type = ping.Kind == ReplyKind.Reply && protocol >= 2 ? DeviceType(link, HidPp.Receiver) : null;
                link.IsReceiver = HidPp.IsReceiver(ping.Kind, protocol, type);
                Log.Info($"Mouse battery: PID {link.ProductId} is {(link.IsReceiver == true ? "a receiver" : "a device")} (HID++ {protocol}{(type is { } t ? $", type {t}" : "")})");
            }
            byte[] slots = link.IsReceiver == true ? [1, 2, 3, 4, 5, 6] : [HidPp.Receiver];
            foreach (byte slot in slots)
                if (Identify(link, slot) is { } mouse) return mouse;
        }
        return null;
    }

    /// <summary>The DEVICE_NAME device type of what answers at this index, or null.</summary>
    private int? DeviceType(HidPpLink link, byte slot)
    {
        bool shortOk = link.Short is not null;
        var index = Exchange(link, HidPp.Request(slot, 0, 0, [(byte)(HidPp.DeviceName >> 8), (byte)HidPp.DeviceName], shortOk));
        if (index.Kind != ReplyKind.Reply || index.Payload[0] == 0) return null;
        var type = Exchange(link, HidPp.Request(slot, index.Payload[0], 2, [], shortOk));
        return type.Kind == ReplyKind.Reply ? type.Payload[0] : null;
    }

    private Mouse? Identify(HidPpLink link, byte slot)
    {
        bool shortOk = link.Short is not null;
        var ping = Exchange(link, HidPp.Request(slot, 0, 1, [0, 0, 0x5A], shortOk));
        if (ping.Kind != ReplyKind.Reply || ping.Payload[0] < 2) return null; // nobody there, asleep, or HID++ 1.0

        byte? FeatureIndex(ushort id)
        {
            var r = Exchange(link, HidPp.Request(slot, 0, 0, [(byte)(id >> 8), (byte)id], shortOk));
            return r.Kind == ReplyKind.Reply && r.Payload[0] != 0 ? r.Payload[0] : null;
        }

        string? name = null;
        if (FeatureIndex(HidPp.DeviceName) is { } nameIndex)
        {
            var type = Exchange(link, HidPp.Request(slot, nameIndex, 2, [], shortOk));
            if (type.Kind == ReplyKind.Reply && !HidPp.IsPointer(type.Payload[0])) return null; // a keyboard, a headset, ...
            name = ReadName(link, slot, nameIndex);
        }

        foreach (ushort feature in new[] { HidPp.UnifiedBattery, HidPp.BatteryStatus, HidPp.BatteryVoltage })
        {
            if (FeatureIndex(feature) is not { } index) continue;
            bool stateOfCharge = true;
            if (feature == HidPp.UnifiedBattery)
            {
                var caps = Exchange(link, HidPp.Request(slot, index, 0, [], shortOk));
                stateOfCharge = caps.Kind != ReplyKind.Reply || HidPp.HasStateOfCharge(caps.Payload);
            }
            return new Mouse(link, slot, name, feature, index, stateOfCharge);
        }
        return null;
    }

    private string? ReadName(HidPpLink link, byte slot, byte nameIndex)
    {
        bool shortOk = link.Short is not null;
        var count = Exchange(link, HidPp.Request(slot, nameIndex, 0, [], shortOk));
        if (count.Kind != ReplyKind.Reply) return null;
        int length = Math.Min((int)count.Payload[0], 64);
        var sb = new StringBuilder();
        for (int i = 0; i < 8 && sb.Length < length; i++)
        {
            var chunk = Exchange(link, HidPp.Request(slot, nameIndex, 1, [(byte)sb.Length], shortOk));
            if (chunk.Kind != ReplyKind.Reply) break;
            string part = HidPp.NameChunk(chunk.Payload, length - sb.Length);
            if (part.Length == 0) break;
            sb.Append(part);
        }
        string name = sb.ToString().Trim();
        return name.Length > 0 ? name : null;
    }

    private bool Read(Mouse m)
    {
        byte function = m.BatteryFeature == HidPp.UnifiedBattery ? (byte)1 : (byte)0;
        var reply = Exchange(m.Link, HidPp.Request(m.Index, m.BatteryIndex, function, [], m.Link.Short is not null));
        if (reply.Kind != ReplyKind.Reply || Parse(m, reply.Payload) is not { } reading) return false;
        Publish(m, reading);
        return true;
    }

    private static BatteryReading? Parse(Mouse m, ReadOnlySpan<byte> payload) => m.BatteryFeature switch
    {
        HidPp.UnifiedBattery => HidPp.ParseUnifiedBattery(payload, m.StateOfCharge),
        HidPp.BatteryStatus => HidPp.ParseBatteryStatus(payload),
        _ => HidPp.ParseBatteryVoltage(payload),
    };

    /// <summary>A report nobody asked for: a battery event of the mouse, or a receiver's link notice.</summary>
    private void Handle(HidPpLink link, byte[] report)
    {
        Interlocked.Increment(ref _unsolicited);
        var m = _mouse;
        if (HidPp.Connection(report) is { } notice && link.IsReceiver != false)
        {
            bool ours = m is not null && m.Link == link && m.Index == notice.Device;
            if (ours && !notice.Linked)
            {
                Publish(_state with { Online = false });
                _nextRead = Now + RetryIntervalMs;
            }
            else if (notice.Linked && (ours || !_state.Online))
            {
                _nextRead = Math.Min(_nextRead, Now + AfterLinkMs); // woke up: read it once it has settled
            }
            return;
        }
        if (m is not null && m.Link == link && HidPp.Event(report, m.Index, m.BatteryIndex) is { } payload &&
            (report[3] >> 4) == 0 && Parse(m, payload) is { } reading)
        {
            Publish(m, reading);
            _nextRead = Now + ReadIntervalMs;
        }
    }

    /// <summary>Sends a request and waits for its answer; other reports are queued for <see cref="Handle"/>.</summary>
    private HidPpReply Exchange(HidPpLink link, byte[] request)
    {
        // A late reply to an earlier, timed-out request must not answer this one: the 2026-12-14
        // case was a feature lookup for 0x1000 taking the reply meant for 0x1004 (index 7).
        HidPp.WithSoftwareId(request, HidPp.SoftwareIds[_requestCount++ % HidPp.SoftwareIds.Length]);
        if (!link.Send(request)) return HidPpReply.None;
        long deadline = Now + ReplyTimeoutMs;
        var handles = new WaitHandle[link.Channels.Count + 1];
        handles[0] = _stop;
        for (int i = 0; i < link.Channels.Count; i++) handles[i + 1] = link.Channels[i].ReadEvent;
        while (true)
        {
            foreach (var channel in link.Channels)
                while (channel.Next() is { } report)
                {
                    var reply = HidPp.Match(report, request);
                    if (reply.Kind != ReplyKind.None) return reply;
                    if (_queued.Count >= MaxQueued) _queued.Dequeue();
                    _queued.Enqueue((link, report));
                }
            long left = deadline - Now;
            if (left <= 0 || link.Broken) return HidPpReply.None;
            if (WaitHandle.WaitAny(handles, (int)left) == 0) return HidPpReply.None; // stopping
        }
    }

    private void Publish(Mouse m, BatteryReading reading)
    {
        var old = _state;
        var now = old with
        {
            Online = true,
            Name = m.Name ?? old.Name,
            Battery = reading,
            ReadAt = DateTime.Now,
            Direct = m.Index == HidPp.Receiver,
        };
        if (!old.Online || old.Battery?.Charge != reading.Charge || old.Level != now.Level)
            Log.Info($"Mouse battery: {now.Name} {reading.Percent}%{(reading.Estimated ? " (estimated)" : "")} {reading.Charge}{(old.Online ? "" : ", answering")}");
        Publish(now);
    }

    private void Publish(BatteryState state)
    {
        var old = _state;
        if (state == old) return;
        if (old.Online && !state.Online) Log.Info($"Mouse battery: {old.Name} not answering (asleep or off), keeping {old.Battery?.Percent}%");
        _state = state;
        if (_test is null) Changed?.Invoke(state);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Set();
        if (_started && !_thread.Join(TimeSpan.FromSeconds(3)))
        {
            Log.Warn("Mouse battery: thread did not stop in time");
            return; // it still uses the events
        }
        _stop.Dispose();
        _wake.Dispose();
    }

    /// <summary>The device being read: where it is and how its battery is asked.</summary>
    private sealed record Mouse(HidPpLink Link, byte Index, string? Name, ushort BatteryFeature, byte BatteryIndex, bool StateOfCharge);
}
