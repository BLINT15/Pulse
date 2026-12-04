using System.Diagnostics;
using System.Runtime.InteropServices;
using Pulse.Core;
using Pulse.Sensors.Interop;

namespace Pulse.Sensors.Fps;

/// <summary>
/// Frame rate of the app in front, measured like PresentMon: a real-time ETW session receives
/// the "present" events of Direct3D (DXGI, D3D9) and of the graphics kernel (DxgKrnl, which also
/// sees Vulkan and OpenGL). Needs no admin rights, only membership in "Performance Log Users".
/// By default the session runs only while a full-screen window is in front (a game), and stops
/// 15 s after that ends. Frames are counted from one source per app, so none is counted twice.
/// </summary>
public sealed unsafe partial class FrameRateMonitor : IDisposable
{
    public const string SessionName = "Pulse.FrameRate";

    private static readonly Guid DxgiProvider = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3D9Provider = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private static readonly Guid DxgKrnlProvider = new("802EC45A-1E99-4B83-9920-87C98277BA9D");
    private static readonly string[] SourceNames = ["DXGI", "D3D9", "DxgKrnl"];

    private static readonly TimeSpan Keep = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StopAfter = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(2);
    private const int MaxPending = 50_000;

    private readonly object _lock = new();          // _pending (ETW thread vs. timer)
    private readonly object _tickLock = new();      // everything else
    private readonly List<(long Stamp, int Source)> _pending = [];
    private readonly List<long>[] _stamps = [[], [], []];
    private readonly Dictionary<int, string> _names = [];
    private readonly Timer _timer;
    private readonly int _ownPid = Environment.ProcessId;
    private volatile int _targetPid;
    private bool _enabled;
    private bool _onlyFullscreen = true;
    private int _forcedPid;
    private long _wantedAt;
    private long _failedAt;
    private string _status = "off";
    private bool _disposed;
    private volatile bool _diagnose;
    private readonly Dictionary<(int Pid, int Source), int> _seen = [];

    // The running session.
    private ulong _session;
    private ulong _trace = Etw.INVALID_PROCESSTRACE_HANDLE;
    private byte* _logFile;
    private char* _nameBuffer;
    private GCHandle _self;
    private Thread? _thread;
    private long _events;

    public FrameRateMonitor() => _timer = new Timer(_ => Tick());

    /// <summary>The newest reading; null when nothing in front presents frames (or it is off).</summary>
    public FrameRateReading? Latest { get; private set; }

    /// <summary>Raised on a timer thread once per second while there is a reading, and once with null when it ends.</summary>
    public event Action<FrameRateReading?>? Updated;

    /// <param name="onlyFullscreen">True: only measure while a full-screen window is in front.</param>
    public void Configure(bool enabled, bool onlyFullscreen)
    {
        lock (_tickLock)
        {
            if (_disposed) return;
            _enabled = enabled;
            _onlyFullscreen = onlyFullscreen;
            _failedAt = 0;
            if (enabled) _timer.Change(TimeSpan.Zero, TimeSpan.FromSeconds(1));
            else
            {
                _timer.Change(Timeout.Infinite, Timeout.Infinite);
                StopSession("turned off");
                _status = "off";
                Publish(null);
            }
        }
    }

    /// <summary>Diagnostics: count every process's present events (shown by <see cref="Describe"/>).</summary>
    public bool Diagnose
    {
        get => _diagnose;
        set
        {
            lock (_lock) _seen.Clear();
            _diagnose = value;
        }
    }

    /// <summary>Test: measure this process regardless of what is in front (0: back to the foreground app).</summary>
    public void ForceTarget(int pid)
    {
        lock (_tickLock) _forcedPid = pid;
    }

    private void Tick()
    {
        lock (_tickLock)
        {
            if (_disposed || !_enabled) return;
            try { TickLocked(); }
            catch (Exception ex) { Log.Error("Frame rate: tick failed", ex); }
        }
    }

    private void TickLocked()
    {
        long now = Stopwatch.GetTimestamp();
        var (pid, fullscreen) = Foreground();
        int target = _forcedPid != 0 ? _forcedPid : pid == _ownPid ? 0 : pid;
        bool wanted = target != 0 && (_forcedPid != 0 || !_onlyFullscreen || fullscreen);
        if (wanted) _wantedAt = now;

        if (wanted && _thread is null)
        {
            if (_failedAt == 0 || Stopwatch.GetElapsedTime(_failedAt) > RetryAfterFailure) StartSession();
        }
        else if (!wanted && _thread is not null && Stopwatch.GetElapsedTime(_wantedAt) > StopAfter)
        {
            StopSession("no full-screen app for 15 s");
        }

        if (target != _targetPid)
        {
            _targetPid = target;
            lock (_lock) _pending.Clear();
            foreach (var list in _stamps) list.Clear();
        }
        if (_thread is null)
        {
            Publish(null);
            if (_failedAt == 0) _status = _onlyFullscreen ? "waiting for a full-screen app" : "waiting";
            return;
        }

        // Move the new time stamps over, drop the old ones.
        lock (_lock)
        {
            foreach (var (stamp, source) in _pending) _stamps[source].Add(stamp);
            _pending.Clear();
        }
        long oldest = now - (long)(Keep.TotalSeconds * Stopwatch.Frequency);
        foreach (var list in _stamps)
        {
            list.Sort(); // events of one provider arrive in order; this is cheap insurance
            int drop = 0;
            while (drop < list.Count && list[drop] < oldest) drop++;
            if (drop > 0) list.RemoveRange(0, drop);
        }

        FrameRateReading? reading = null;
        if (wanted)
        {
            // One source per app: Direct3D's own events when there are any, the kernel's otherwise.
            for (int source = 0; source < _stamps.Length && reading is null; source++)
            {
                if (FrameStats.Compute(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_stamps[source]), Stopwatch.Frequency, now) is { } r)
                    reading = new FrameRateReading(target, NameOf(target), r.Fps, r.FrameTimeMs, r.OnePercentLow, SourceNames[source]);
            }
        }
        _status = $"measuring pid {target} ({NameOf(target)}), {Interlocked.Read(ref _events)} events" +
                  (reading is null ? ", no frames" : $", {reading.Fps:0.0} fps via {reading.Api}");
        Publish(reading);
    }

    private void Publish(FrameRateReading? reading)
    {
        var previous = Latest;
        Latest = reading;
        if (reading is null && previous is null) return;
        var handlers = Updated;
        if (handlers is null) return;
        foreach (Action<FrameRateReading?> handler in handlers.GetInvocationList())
        {
            try { handler(reading); }
            catch (Exception ex) { Log.Error("Frame rate subscriber failed", ex); }
        }
    }

    private string NameOf(int pid)
    {
        if (_names.TryGetValue(pid, out var name)) return name;
        try
        {
            using var p = Process.GetProcessById(pid);
            name = p.ProcessName;
        }
        catch
        {
            name = $"pid {pid}";
        }
        if (_names.Count > 64) _names.Clear();
        _names[pid] = name;
        return name;
    }

    // ---- the ETW session ---------------------------------------------------------------------

    private void StartSession()
    {
        uint size;
        byte* properties = Etw.NewProperties(SessionName, out size);
        try
        {
            Etw.SetBuffers(properties, bufferKb: 64, min: 4, max: 32, flushSeconds: 1);
            int error = Etw.StartTrace(out _session, SessionName, properties);
            if (error == Etw.ERROR_ALREADY_EXISTS)
            {
                // Left over by a Pulse that did not exit cleanly: sessions outlive their process.
                StopByName();
                properties = Reinit(properties, out size);
                error = Etw.StartTrace(out _session, SessionName, properties);
                Log.Info($"Frame rate: replaced a session left over from before ({error})");
            }
            if (error != Etw.ERROR_SUCCESS)
            {
                Fail(error == Etw.ERROR_ACCESS_DENIED
                    ? "access denied: the user must be a member of 'Performance Log Users' (sign out and in after joining)"
                    : $"StartTrace failed with {error}");
                return;
            }

            int dxgi = Etw.EnableProvider(_session, DxgiProvider, 0x8000000000000002, [42, 55]);   // Present_Start, PresentMultiplaneOverlay_Start
            int d3d9 = Etw.EnableProvider(_session, D3D9Provider, 0x8000000000000002, [1]);        // Present_Start
            int kernel = Etw.EnableProvider(_session, DxgKrnlProvider, 0x8000001, [171]);          // PresentHistory_Start (Base | Present)
            if (dxgi != 0 && d3d9 != 0 && kernel != 0)
            {
                StopByName();
                Fail($"no provider could be enabled (DXGI {dxgi}, D3D9 {d3d9}, DxgKrnl {kernel})");
                return;
            }

            _nameBuffer = (char*)Marshal.StringToHGlobalUni(SessionName);
            _self = GCHandle.Alloc(this);
            _logFile = Etw.NewLogFile(_nameBuffer, &OnEvent, GCHandle.ToIntPtr(_self));
            _trace = Etw.OpenTrace(_logFile);
            if (_trace == Etw.INVALID_PROCESSTRACE_HANDLE)
            {
                int openError = Marshal.GetLastPInvokeError();
                StopByName();
                FreeConsumer();
                Fail($"OpenTrace failed ({openError})");
                return;
            }

            ulong trace = _trace;
            _thread = new Thread(() =>
            {
                ulong handle = trace;
                int result = Etw.ProcessTrace(&handle, 1, 0, 0);
                if (result != 0) Log.Info($"Frame rate: event processing ended ({result})");
            })
            { Name = "Pulse.FrameRate", IsBackground = true, Priority = ThreadPriority.BelowNormal };
            _thread.Start();
            _failedAt = 0;
            Log.Info($"Frame rate: ETW session started (DXGI {dxgi}, D3D9 {d3d9}, DxgKrnl {kernel})");
        }
        finally
        {
            NativeMemory.Free(properties);
        }
    }

    private static byte* Reinit(byte* old, out uint size)
    {
        NativeMemory.Free(old);
        var p = Etw.NewProperties(SessionName, out size);
        Etw.SetBuffers(p, bufferKb: 64, min: 4, max: 32, flushSeconds: 1);
        return p;
    }

    private void StopSession(string why)
    {
        if (_thread is null) return;
        uint lost = StopByName();
        if (_trace != Etw.INVALID_PROCESSTRACE_HANDLE) Etw.CloseTrace(_trace);
        _trace = Etw.INVALID_PROCESSTRACE_HANDLE;
        if (!_thread.Join(TimeSpan.FromSeconds(2))) Log.Warn("Frame rate: the event thread did not stop in 2 s");
        _thread = null;
        FreeConsumer();
        lock (_lock) _pending.Clear();
        foreach (var list in _stamps) list.Clear();
        Log.Info($"Frame rate: ETW session stopped ({why}); {Interlocked.Exchange(ref _events, 0)} events, {lost} lost");
    }

    /// <returns>Events the session lost (buffers full).</returns>
    private static uint StopByName()
    {
        byte* properties = Etw.NewProperties(SessionName, out _);
        try
        {
            int error = Etw.ControlTrace(0, SessionName, properties, Etw.EVENT_TRACE_CONTROL_STOP);
            return error == Etw.ERROR_SUCCESS ? Etw.EventsLost(properties) : 0;
        }
        finally
        {
            NativeMemory.Free(properties);
        }
    }

    private void FreeConsumer()
    {
        if (_logFile is not null) NativeMemory.Free(_logFile);
        _logFile = null;
        if (_nameBuffer is not null) Marshal.FreeHGlobal((nint)_nameBuffer);
        _nameBuffer = null;
        if (_self.IsAllocated) _self.Free();
    }

    private void Fail(string why)
    {
        _failedAt = Stopwatch.GetTimestamp();
        _status = "error: " + why;
        Log.Warn($"Frame rate: {why}; trying again in {RetryAfterFailure.TotalMinutes:0} min");
    }

    /// <summary>ETW thread, for every delivered event: must be quick and must never throw.</summary>
    [UnmanagedCallersOnly]
    private static void OnEvent(byte* record)
    {
        try
        {
            var context = *(nint*)(record + Etw.RecordUserContext);
            if (context == 0 || GCHandle.FromIntPtr(context).Target is not FrameRateMonitor self) return;
            self.Record(record);
        }
        catch
        {
            // Nothing may escape into native code.
        }
    }

    private void Record(byte* record)
    {
        Interlocked.Increment(ref _events);
        int pid = *(int*)(record + Etw.RecordProcessId);
        var provider = *(Guid*)(record + Etw.RecordProviderId);
        int source = provider == DxgiProvider ? 0 : provider == D3D9Provider ? 1 : provider == DxgKrnlProvider ? 2 : -1;
        if (_diagnose)
        {
            lock (_lock) _seen[(pid, source)] = _seen.GetValueOrDefault((pid, source)) + 1;
        }
        if (pid != _targetPid || pid == 0 || source < 0) return;
        long stamp = *(long*)(record + Etw.RecordTimeStamp);
        lock (_lock)
        {
            if (_pending.Count < MaxPending) _pending.Add((stamp, source));
        }
    }

    // ---- what is in front -----------------------------------------------------------------------

    /// <summary>The foreground window's process, and whether that window covers its whole monitor.</summary>
    private static (int Pid, bool Fullscreen) Foreground()
    {
        nint hwnd = GetForegroundWindow();
        if (hwnd == 0) return (0, false);
        GetWindowThreadProcessId(hwnd, out uint pid);

        char* cls = stackalloc char[64];
        int length = GetClassNameW(hwnd, cls, 64);
        var name = new ReadOnlySpan<char>(cls, Math.Max(0, length));
        if (name is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return ((int)pid, false);

        if (!GetWindowRect(hwnd, out var r)) return ((int)pid, false);
        nint monitor = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
        var info = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        if (monitor == 0 || !GetMonitorInfoW(monitor, &info)) return ((int)pid, false);
        var m = info.rcMonitor;
        bool covers = r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
        return ((int)pid, covers);
    }

    public string Describe()
    {
        lock (_tickLock)
        {
            var r = Latest;
            string reading = r is null ? "no reading" : $"{r.ProcessName} {r.Fps:0.0} fps, {r.FrameTimeMs:0.00} ms, 1% low {(r.OnePercentLowFps is { } low ? low.ToString("0.0") : "-")}, {r.Api}";
            var counts = string.Join(", ", _stamps.Select((l, i) => $"{SourceNames[i]} {l.Count}"));
            string seen = "";
            if (_diagnose)
            {
                lock (_lock)
                {
                    seen = "; presenters since diag on: " + string.Join(", ", _seen.OrderByDescending(kv => kv.Value).Take(8)
                        .Select(kv => $"{NameOf(kv.Key.Pid)}({kv.Key.Pid}) {(kv.Key.Source >= 0 ? SourceNames[kv.Key.Source] : "?")} {kv.Value}"));
                }
            }
            return $"fps: {(_enabled ? "on" : "off")}{(_onlyFullscreen ? " (full screen only)" : "")}{(_forcedPid != 0 ? $", forced pid {_forcedPid}" : "")}; " +
                   $"{_status}; {reading}; kept stamps: {counts}{seen}";
        }
    }

    public void Dispose()
    {
        lock (_tickLock)
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Dispose();
            StopSession("exit");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    [LibraryImport("user32.dll")]
    private static partial int GetClassNameW(nint hwnd, char* name, int max);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint hwnd, out RECT rect);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint hwnd, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(nint monitor, MONITORINFO* info);
}
