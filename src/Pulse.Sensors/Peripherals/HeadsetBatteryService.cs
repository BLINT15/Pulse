using System.Text;
using Pulse.Core;
using Pulse.Sensors.Interop;

namespace Pulse.Sensors.Peripherals;

/// <summary>
/// Reads the battery of an Audeze Maxwell headset through its USB dongle (see
/// <see cref="AudezeMaxwell"/>). Its own background thread: asks every minute, every 15 seconds
/// while the headset does not answer, and keeps the last value meanwhile (switched off). When
/// the headset is switched on or off, the dongle comes back as a new device, so a broken handle
/// is simply opened again. Only the battery is asked; nothing is set on the headset.
/// </summary>
public sealed class HeadsetBatteryService : IBatteryDevice
{
    private const long ReadIntervalMs = 60_000;
    private const long RetryIntervalMs = 15_000;
    private const int ReplyTimeoutMs = 2_500; // right after switching on, the headset is busy for about a second
    private const int PollMs = 50;            // as often as Audeze's own app asks

    private readonly Thread _thread;
    private readonly ManualResetEvent _stop = new(false);
    private readonly AutoResetEvent _wake = new(false);
    private HidChannel? _channel;
    private string? _model;
    private long _nextRead;
    private volatile bool _refresh;
    private volatile string _device = "";
    private volatile BatteryState _state = BatteryState.None;
    private volatile BatteryState? _test;
    private bool _started;
    private bool _disposed;

    public HeadsetBatteryService()
    {
        _thread = new Thread(Run) { Name = "Pulse.Headset", IsBackground = true, Priority = ThreadPriority.BelowNormal };
    }

    public event Action<BatteryState>? Changed;

    public BatteryState State => _test ?? _state;

    public void Start()
    {
        if (_started) return;
        _started = true;
        _thread.Start();
    }

    public void Refresh()
    {
        if (_disposed) return;
        _refresh = true;
        _wake.Set();
    }

    public void SetTest(BatteryState? state)
    {
        _test = state;
        Changed?.Invoke(State);
    }

    public string Describe()
    {
        var s = _state;
        var sb = new StringBuilder("headset: ");
        if (!s.Known) sb.Append(_device.Length == 0 ? "no Audeze Maxwell dongle found" : "dongle found, the headset has not answered yet (off?)");
        else
            sb.Append($"{s.Name ?? "?"} {s.Battery!.Value.Percent}%, {(s.Online ? "online" : "not answering (last value)")}, read {s.ReadAt:HH:mm:ss}, level {s.Level}");
        if (_device.Length > 0) sb.Append("; dongle: ").Append(_device);
        if (_test is { } t) sb.Append($"; TEST VALUE SHOWN: {t.Battery?.Percent}% {(t.Online ? "online" : "off")}");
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
                if (_refresh)
                {
                    _refresh = false;
                    _nextRead = 0;
                }
                if (Now >= _nextRead)
                {
                    // While it answered, a second try covers a reply that got lost (Audeze's app
                    // reading it first); a switched-off headset gets one try every 15 seconds.
                    bool ok = TryRead() || (_state.Online && !_stop.WaitOne(0) && TryRead());
                    if (!ok) Publish(_state with { Online = false });
                    _nextRead = Now + (ok ? ReadIntervalMs : RetryIntervalMs);
                }
                long due = _nextRead - Now;
                if (due > 0) WaitHandle.WaitAny([_stop, _wake], (int)Math.Min(due, int.MaxValue));
            }
        }
        catch (Exception ex)
        {
            Log.Error("Headset battery: stopped", ex);
        }
        finally
        {
            Close();
        }
    }

    private bool TryRead()
    {
        if (_channel is null || _channel.Broken)
        {
            Close();
            Open();
        }
        if (_channel is not { } channel) return false;

        if (!channel.Write(AudezeMaxwell.BatteryRequest())) return false;
        var stream = new AudezeMaxwell.MessageStream();
        long deadline = Now + ReplyTimeoutMs;
        while (Now < deadline)
        {
            if (_stop.WaitOne(PollMs)) return false;
            if (channel.GetInputReport(AudezeMaxwell.InputReport) is not { } report) return false;
            stream.Add(report);
            while (stream.Next() is { } message)
            {
                if (AudezeMaxwell.BatteryPercent(message) is { } percent)
                {
                    Publish(percent);
                    return true;
                }
                if (AudezeMaxwell.BatteryRefused(message)) return false;
            }
        }
        return false;
    }

    /// <summary>Opens the control collection of the first Maxwell dongle that is plugged in.</summary>
    private void Open()
    {
        foreach (var path in HidNative.InterfacePaths(HidNative.HidInterface))
        {
            if (!path.Contains("vid_3329", StringComparison.OrdinalIgnoreCase)) continue;
            int productId = HidNative.ProductId(path);
            if (AudezeMaxwell.Model(productId) is not { } model) continue;

            var handle = HidNative.CreateFile(path, HidNative.GENERIC_READ | HidNative.GENERIC_WRITE,
                HidNative.FILE_SHARE_READ_WRITE, 0, HidNative.OPEN_EXISTING, HidNative.FILE_FLAG_OVERLAPPED, 0);
            if (handle.IsInvalid)
            {
                handle.Dispose();
                continue;
            }
            if (HidNative.Caps(handle) is not { } caps || !AudezeMaxwell.IsControl(caps.UsagePage, caps.InputReportByteLength, caps.OutputReportByteLength))
            {
                handle.Dispose();
                continue;
            }
            _channel = new HidChannel(handle, caps.InputReportByteLength, caps.OutputReportByteLength);
            string device = $"{model}, PID {productId:X4}";
            if (device != _device) Log.Info($"Headset battery: Audeze {device} dongle opened");
            _device = device;
            _model = model;
            return;
        }
    }

    private void Close()
    {
        _channel?.Dispose();
        _channel = null;
    }

    private void Publish(int percent)
    {
        var old = _state;
        var now = old with
        {
            Online = true,
            Name = _model ?? old.Name,
            Battery = new BatteryReading(percent, false, ChargeState.Unknown),
            ReadAt = DateTime.Now,
        };
        if (!old.Online || old.Level != now.Level)
            Log.Info($"Headset battery: {now.Name} {percent}%{(old.Online ? "" : ", answering")}");
        Publish(now);
    }

    private void Publish(BatteryState state)
    {
        var old = _state;
        if (state == old) return;
        if (old.Online && !state.Online) Log.Info($"Headset battery: {old.Name} not answering (off), keeping {old.Battery?.Percent}%");
        _state = state;
        if (_test is null) Changed?.Invoke(state);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Set();
        if (_started && !_thread.Join(TimeSpan.FromSeconds(4)))
        {
            Log.Warn("Headset battery: thread did not stop in time");
            return;
        }
        _stop.Dispose();
        _wake.Dispose();
    }
}
