using System.Diagnostics;
using System.Runtime.InteropServices;
using Pulse.Core;

namespace Pulse.Media.Audio;

/// <summary>
/// Spectrum bars of whatever the default output device plays. Runs on its own MTA thread at
/// ~30 fps, and only while it is wanted: someone subscribed, media is playing and no
/// full-screen app (game, video) is in front. Otherwise the capture is closed and the thread sleeps.
///
/// Device robustness (the weak spot of the tool this replaces): default-device changes come from
/// IMMNotificationClient and reopen the capture after a short settle time; a device that vanishes
/// mid-capture (AUDCLNT_E_DEVICE_INVALIDATED) is reopened the same way; any other failure retries
/// with exponential backoff. None of these are errors from the user's point of view.
/// </summary>
public sealed class AudioVisualizer : IDisposable
{
    public const int BandCount = 20;

    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(33);
    private static readonly TimeSpan DeviceSettleTime = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan FullscreenCheckInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan HealthyAfter = TimeSpan.FromSeconds(5);
    private static readonly float[] Silence = new float[BandCount];

    private readonly MediaService _media;
    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private readonly SampleRing _ring = new(8192);
    private readonly SpectrumAnalyzer _analyzer = new(BandCount);
    private readonly float[] _levels = new float[BandCount];
    private volatile bool _stop;
    private volatile bool _deviceChanged;
    private int _demand;
    private volatile bool _mediaPlaying;
    private volatile bool _force;

    // Stats (written on the visualizer thread, read by Describe).
    private volatile string _state = "idle";
    private volatile string _device = "-";
    private long _frames;
    private int _opens;
    private int _deviceChanges;
    private int _reopensAfterLoss;
    private int _failures;
    private volatile string? _lastProblem;

    public AudioVisualizer(MediaService media)
    {
        _media = media;
        _media.Changed += OnMediaChanged;
        _mediaPlaying = media.Current?.IsPlaying == true;
        _thread = new Thread(Run) { Name = "Pulse.Visualizer", IsBackground = true };
        _thread.SetApartmentState(ApartmentState.MTA);
    }

    /// <summary>
    /// New bar heights (fresh array of <see cref="BandCount"/> values in [0, 1]); raised on the
    /// visualizer thread. A final all-zero frame is sent when it stops.
    /// </summary>
    public event Action<float[]>? FrameReady;

    public void Start() => _thread.Start();

    /// <summary>Keep the visualizer running (while media plays) until the token is disposed.</summary>
    public IDisposable RequestFrames()
    {
        Interlocked.Increment(ref _demand);
        _wake.Set();
        return new Demand(this);
    }

    public string Describe() =>
        $"visualizer: {_state} device='{_device}' frames={Interlocked.Read(ref _frames)} opens={_opens} " +
        $"deviceChanges={_deviceChanges} reopenedAfterLoss={_reopensAfterLoss} failures={_failures} " +
        $"demand={Volatile.Read(ref _demand)} mediaPlaying={_mediaPlaying}{(_force ? " forced" : "")}" +
        (_lastProblem is { } p ? $"\nlast problem: {p}" : "");

    /// <summary>
    /// Test hook (control pipe): capture even while no media session plays, to exercise device
    /// changes without sound. Frames are produced but the taskbar only shows them during playback.
    /// </summary>
    public bool ForceCapture
    {
        get => _force;
        set
        {
            _force = value;
            _wake.Set();
        }
    }

    /// <summary>Test hook (control pipe): behave as if the default device had changed.</summary>
    public void SimulateDeviceChange()
    {
        Log.Info("Visualizer: simulated default output change");
        _deviceChanged = true;
        _wake.Set();
    }

    private void OnMediaChanged(MediaSnapshot? snapshot)
    {
        bool playing = snapshot?.IsPlaying == true;
        if (playing == _mediaPlaying) return;
        _mediaPlaying = playing;
        _wake.Set();
    }

    // ---- visualizer thread ------------------------------------------------------------------

    private void Run()
    {
        IMMDeviceEnumerator? enumerator = null;
        NotificationClient? notifications = null;
        LoopbackCapture? capture = null;
        int failures = 0;
        long retryAt = 0;
        long openedAt = 0;
        long lastFullscreenCheck = 0;
        bool fullscreen = false;
        bool publishedSilence = true;
        long lastFrame = Stopwatch.GetTimestamp();

        void Close(string reason)
        {
            if (capture is null) return;
            capture.Dispose();
            capture = null;
            Log.Debug($"Visualizer: capture closed ({reason})");
        }

        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            notifications = new NotificationClient(this);
            enumerator.RegisterEndpointNotificationCallback(notifications);

            while (!_stop)
            {
                if (Stopwatch.GetElapsedTime(lastFullscreenCheck) > FullscreenCheckInterval)
                {
                    lastFullscreenCheck = Stopwatch.GetTimestamp();
                    bool now = FullscreenState.AppInFront();
                    if (now != fullscreen) Log.Info($"Visualizer: {(now ? "paused, a full-screen app is in front" : "full-screen app gone")}");
                    fullscreen = now;
                }

                bool wanted = (Volatile.Read(ref _demand) > 0 && _mediaPlaying || _force) && !fullscreen;
                if (!wanted)
                {
                    Close("not needed");
                    _state = fullscreen ? "paused (full screen)" : "idle";
                    if (!publishedSilence)
                    {
                        Array.Clear(_levels);
                        Publish(Silence);
                        publishedSilence = true;
                    }
                    _wake.WaitOne(FullscreenCheckInterval);
                    continue;
                }

                if (_deviceChanged)
                {
                    _deviceChanged = false;
                    Interlocked.Increment(ref _deviceChanges);
                    Close("default device changed");
                    // Let the new device settle (Bluetooth headsets switch profiles here).
                    retryAt = Stopwatch.GetTimestamp() + (long)(DeviceSettleTime.TotalSeconds * Stopwatch.Frequency);
                    failures = 0;
                }

                if (capture is null)
                {
                    long now = Stopwatch.GetTimestamp();
                    if (now < retryAt)
                    {
                        _state = failures > 0 ? $"retrying in {Stopwatch.GetElapsedTime(now, retryAt).TotalSeconds:0.0} s" : "waiting for device";
                        _wake.WaitOne(TimeSpan.FromTicks(Math.Max(1, (retryAt - now) * TimeSpan.TicksPerSecond / Stopwatch.Frequency)));
                        continue;
                    }
                    try
                    {
                        capture = LoopbackCapture.OpenDefault(enumerator);
                        if (capture is null)
                        {
                            _state = "no output device";
                            _device = "-";
                            retryAt = now + 5 * Stopwatch.Frequency;
                            continue;
                        }
                        _analyzer.SetSampleRate(capture.Format.SampleRate);
                        _device = capture.DeviceName;
                        _state = "capturing";
                        openedAt = Stopwatch.GetTimestamp();
                        lastFrame = openedAt;
                        Interlocked.Increment(ref _opens);
                        Log.Info($"Visualizer: capturing '{capture.DeviceName}' ({capture.Format})");
                    }
                    catch (Exception ex)
                    {
                        failures++;
                        Interlocked.Increment(ref _failures);
                        retryAt = Stopwatch.GetTimestamp() + (long)(Backoff.Delay(failures).TotalSeconds * Stopwatch.Frequency);
                        Report($"open failed: {Describe(ex)}", failures);
                        continue;
                    }
                }

                // Capture and draw one frame.
                try
                {
                    int got = capture.Drain(_ring);
                    long now = Stopwatch.GetTimestamp();
                    if (got == 0)
                    {
                        // Loopback delivers nothing while nothing plays: feed silence so the bars fall.
                        int missing = (int)(Stopwatch.GetElapsedTime(lastFrame, now).TotalSeconds * capture.Format.SampleRate);
                        if (missing > 0) _ring.WriteSilence(missing);
                    }
                    lastFrame = now;
                    if (failures > 0 && Stopwatch.GetElapsedTime(openedAt) > HealthyAfter) failures = 0;

                    bool any = _analyzer.Process(_ring, _levels);
                    if (any || !publishedSilence)
                    {
                        Publish((float[])_levels.Clone());
                        publishedSilence = !any;
                    }
                }
                catch (COMException ex) when (Wasapi.IsDeviceGone(ex.HResult))
                {
                    // The device was unplugged, disabled or reconfigured: reopen whatever is default now.
                    Interlocked.Increment(ref _reopensAfterLoss);
                    Log.Info($"Visualizer: '{capture?.DeviceName}' went away ({Wasapi.Describe(ex.HResult)}), reopening");
                    Close("device lost");
                    retryAt = Stopwatch.GetTimestamp() + (long)(DeviceSettleTime.TotalSeconds * Stopwatch.Frequency);
                    continue;
                }
                catch (Exception ex)
                {
                    failures++;
                    Interlocked.Increment(ref _failures);
                    Close("capture failed");
                    retryAt = Stopwatch.GetTimestamp() + (long)(Backoff.Delay(failures).TotalSeconds * Stopwatch.Frequency);
                    Report($"capture failed: {Describe(ex)}", failures);
                    continue;
                }

                _wake.WaitOne(FrameInterval);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Visualizer thread stopped", ex);
            _state = "stopped (error)";
        }
        finally
        {
            Close("shutdown");
            if (enumerator is not null)
            {
                try
                {
                    if (notifications is not null) enumerator.UnregisterEndpointNotificationCallback(notifications);
                }
                catch { /* shutting down */ }
                Marshal.ReleaseComObject(enumerator);
            }
        }
    }

    private void Publish(float[] levels)
    {
        Interlocked.Increment(ref _frames);
        foreach (var handler in FrameReady?.GetInvocationList() ?? [])
        {
            try { ((Action<float[]>)handler)(levels); }
            catch (Exception ex) { Log.Error("Visualizer: frame handler failed", ex); }
        }
    }

    private void Report(string problem, int failures)
    {
        _lastProblem = $"{DateTime.Now:HH:mm:ss} {problem}";
        _state = "retrying";
        // First failure and then every 5th, so a long outage does not flood the log.
        if (failures == 1 || failures % 5 == 0)
            Log.Warn($"Visualizer: {problem} (attempt {failures}, next try in {Backoff.Delay(failures).TotalSeconds:0.##} s)");
    }

    private static string Describe(Exception ex) =>
        ex is COMException com ? $"{Wasapi.Describe(com.HResult)} {com.Message.Trim()}" : $"{ex.GetType().Name}: {ex.Message}";

    public void Dispose()
    {
        _media.Changed -= OnMediaChanged;
        _stop = true;
        _wake.Set();
        if (_thread.IsAlive) _thread.Join(TimeSpan.FromSeconds(2));
    }

    private sealed class Demand(AudioVisualizer owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Interlocked.Decrement(ref owner._demand);
                owner._wake.Set();
            }
        }
    }

    /// <summary>Called by the audio service on its own threads: only set flags, never block.</summary>
    private sealed class NotificationClient(AudioVisualizer owner) : IMMNotificationClient
    {
        public void OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? defaultDeviceId)
        {
            if (flow != EDataFlow.Render || role != ERole.Console) return;
            Log.Info($"Visualizer: default output changed ({defaultDeviceId ?? "none"})");
            owner._deviceChanged = true;
            owner._wake.Set();
        }

        public void OnDeviceStateChanged(string deviceId, uint newState) { }

        public void OnDeviceAdded(string deviceId) { }

        public void OnDeviceRemoved(string deviceId) { }

        public void OnPropertyValueChanged(string deviceId, PropertyKey key) { }
    }
}
