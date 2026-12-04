using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Pulse.Core;

namespace Pulse.Media.Audio;

public enum EndpointKind { Speakers, Headphones, Headset, Display, Microphone, Other }

/// <summary>One active endpoint. Volume is 0..1.</summary>
public sealed record AudioEndpoint(string Id, string Name, string FullName, EndpointKind Kind, bool IsDefault, float Volume, bool Muted);

/// <summary>Active outputs, the default output and the default microphone.</summary>
public sealed record AudioState(IReadOnlyList<AudioEndpoint> Outputs, AudioEndpoint? Output, AudioEndpoint? Input)
{
    public static readonly AudioState Empty = new([], null, null);

    public bool SameAs(AudioState other) =>
        Outputs.SequenceEqual(other.Outputs) && Output == other.Output && Input == other.Input;
}

/// <summary>Short, human names for endpoints ("Q70A", "HyperX QuadCast 2") and their kind.</summary>
public static class EndpointNames
{
    // Windows calls most endpoints "Speakers" or "Microphone" and puts the real name in the
    // interface name: "Speakers (Audeze Maxwell)". HDMI endpoints carry the display's name.
    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "Speakers", "Speaker", "Headphones", "Headphone", "Headset", "Headset Earphone", "Earphones",
        "Headset Microphone", "Microphone", "Microphone Array", "Line", "Line In", "Line Out",
        "Digital Audio (S/PDIF)", "Digital Output", "SPDIF Out", "Stereo Mix", "Output", "Input",
        "Hangszórók", "Hangszóró", "Fejhallgató", "Fejhallgató-mikrofon", "Headset-fülhallgató",
        "Mikrofon", "Mikrofontömb", "Vonalbemenet", "Vonalkimenet", "Sztereó keverő",
    };

    public static string Short(string? deviceDescription, string? interfaceName, string? friendlyName)
    {
        string desc = deviceDescription?.Trim() ?? "";
        string iface = interfaceName?.Trim() ?? "";
        if (desc.Length > 0 && !Generic.Contains(desc)) return desc;
        if (iface.Length > 0)
        {
            // Bluetooth profiles: "AirPods Pro Stereo", "AirPods Pro Hands-Free AG Audio".
            foreach (var suffix in (string[])[" Hands-Free AG Audio", " Hands-Free", " Stereo"])
                if (iface.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && iface.Length > suffix.Length)
                    return iface[..^suffix.Length];
            return iface;
        }
        return friendlyName?.Trim() is { Length: > 0 } f ? f : desc.Length > 0 ? desc : "?";
    }

    /// <summary>From PKEY_AudioEndpoint_FormFactor.</summary>
    public static EndpointKind Kind(uint? formFactor) => formFactor switch
    {
        1 or 2 or 7 or 8 => EndpointKind.Speakers,   // speakers, line level, digital passthrough, S/PDIF
        3 => EndpointKind.Headphones,
        4 => EndpointKind.Microphone,
        5 or 6 => EndpointKind.Headset,               // headset, handset
        9 => EndpointKind.Display,                    // HDMI / DisplayPort display
        _ => EndpointKind.Other,
    };
}

/// <summary>
/// The system's audio endpoints: lists outputs, switches the default output, sets volume and
/// mutes the microphone. Everything runs on one MTA thread ("Pulse.Audio") because some calls
/// block for a while (a Bluetooth headset can take hundreds of milliseconds to become the
/// default). Callers only enqueue; state comes back through <see cref="Changed"/>.
/// </summary>
public sealed class AudioDevices : IDisposable
{
    private static readonly TimeSpan RefreshDelay = TimeSpan.FromMilliseconds(150);
    private static Guid _eventContext = Guid.NewGuid();

    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;
    private readonly Dictionary<string, float> _pendingVolumes = new();
    private readonly VolumeCallback _volumeCallback;
    private volatile AudioState _state = AudioState.Empty;
    private volatile bool _stop;

    // Worker thread only.
    private IMMDeviceEnumerator? _enumerator;
    private IPolicyConfig? _policy;
    private NotificationClient? _notifications;
    private (string Id, IAudioEndpointVolume Volume)? _watchedOutput, _watchedInput;
    private long _refreshAt;

    private long _refreshes;
    private long _switches;
    private long _errors;
    private volatile string? _lastProblem;

    public AudioDevices()
    {
        _volumeCallback = new VolumeCallback(this);
        _thread = new Thread(Run) { Name = "Pulse.Audio", IsBackground = true };
        _thread.SetApartmentState(ApartmentState.MTA);
    }

    public AudioState Current => _state;

    /// <summary>Raised on the audio thread whenever <see cref="Current"/> changes.</summary>
    public event Action<AudioState>? Changed;

    /// <summary>Also switch the default communications device (calls) along with the output.</summary>
    public bool SwitchCommunications { get; set; } = true;

    public void Start() => _thread.Start();

    public void SetDefaultOutput(string id) => Enqueue(() => DoSetDefaultOutput(id));

    /// <summary>Coalesced: while a slider is dragged only the latest value per device is applied.</summary>
    public void SetVolume(string id, float level)
    {
        bool schedule;
        lock (_pendingVolumes)
        {
            schedule = _pendingVolumes.Count == 0;
            _pendingVolumes[id] = Math.Clamp(level, 0f, 1f);
        }
        if (schedule) Enqueue(ApplyPendingVolumes);
    }

    public void SetMute(string id, bool mute) => Enqueue(() =>
    {
        WithVolume(id, v => v.SetMute(mute, ref _eventContext));
        ScheduleRefresh(TimeSpan.Zero);
    });

    /// <summary>Toggle the default microphone; <paramref name="done"/> gets its new state (null: no microphone).</summary>
    public void ToggleInputMute(Action<AudioEndpoint?>? done = null) => Enqueue(() =>
    {
        AudioEndpoint? result = null;
        try
        {
            if (DefaultId(EDataFlow.Capture) is { } id)
            {
                WithVolume(id, v =>
                {
                    v.GetMute(out bool muted);
                    v.SetMute(!muted, ref _eventContext);
                });
                Refresh();
                result = _state.Input;
                Log.Info($"Audio: microphone '{result?.Name}' {(result?.Muted == true ? "muted" : "unmuted")}");
            }
            else
            {
                Log.Info("Audio: no microphone to mute");
            }
        }
        finally
        {
            done?.Invoke(result);
        }
    });

    public void RequestRefresh() => Enqueue(() => ScheduleRefresh(TimeSpan.Zero));

    public string Describe()
    {
        var s = _state;
        var lines = new List<string>
        {
            $"audio: output='{s.Output?.Name}' {Percent(s.Output)} | mic='{s.Input?.Name}' {Percent(s.Input)} " +
            $"refreshes={Interlocked.Read(ref _refreshes)} switches={Interlocked.Read(ref _switches)} errors={Interlocked.Read(ref _errors)}",
        };
        for (int i = 0; i < s.Outputs.Count; i++)
        {
            var o = s.Outputs[i];
            lines.Add($"  #{i} {(o.IsDefault ? "*" : " ")} {o.Name} [{o.Kind}] {Percent(o)}  ({o.FullName}) id={o.Id}");
        }
        if (_lastProblem is { } p) lines.Add($"last problem: {p}");
        return string.Join("\n", lines);

        static string Percent(AudioEndpoint? e) => e is null ? "-" : $"{e.Volume * 100:0}%{(e.Muted ? " muted" : "")}";
    }

    // ---- worker ----------------------------------------------------------------------------

    private void Enqueue(Action action)
    {
        try { _queue.Add(action); }
        catch (InvalidOperationException) { /* shutting down */ }
    }

    private void ScheduleRefresh(TimeSpan delay)
    {
        long at = Stopwatch.GetTimestamp() + (long)(delay.TotalSeconds * Stopwatch.Frequency);
        if (_refreshAt == 0 || at < _refreshAt) _refreshAt = at;
    }

    private void Run()
    {
        try
        {
            _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            _notifications = new NotificationClient(this);
            _enumerator.RegisterEndpointNotificationCallback(_notifications);
            Refresh();
            Log.Info($"Audio: ready. {_state.Outputs.Count} outputs, default '{_state.Output?.Name}', microphone '{_state.Input?.Name}'");
        }
        catch (Exception ex)
        {
            Problem("start failed", ex);
        }

        while (!_stop)
        {
            int timeout = Timeout.Infinite;
            if (_refreshAt != 0)
                timeout = (int)Math.Clamp(Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), _refreshAt).TotalMilliseconds, 0, int.MaxValue);
            try
            {
                if (_queue.TryTake(out var action, timeout)) action();
            }
            catch (Exception ex)
            {
                Problem("operation failed", ex);
            }
            if (_refreshAt != 0 && Stopwatch.GetTimestamp() >= _refreshAt)
            {
                _refreshAt = 0;
                try { Refresh(); }
                catch (Exception ex) { Problem("refresh failed", ex); }
            }
        }

        // Shutdown on the same thread that owns the COM objects.
        Unwatch(ref _watchedOutput);
        Unwatch(ref _watchedInput);
        try
        {
            if (_enumerator is not null && _notifications is not null) _enumerator.UnregisterEndpointNotificationCallback(_notifications);
        }
        catch { /* shutting down */ }
        if (_policy is not null) Marshal.ReleaseComObject(_policy);
        if (_enumerator is not null) Marshal.ReleaseComObject(_enumerator);
    }

    private void Refresh()
    {
        if (_enumerator is null) return;
        Interlocked.Increment(ref _refreshes);
        string? defaultOut = DefaultId(EDataFlow.Render);
        string? defaultIn = DefaultId(EDataFlow.Capture);

        var outputs = new List<AudioEndpoint>();
        _enumerator.EnumAudioEndpoints(EDataFlow.Render, Wasapi.DEVICE_STATE_ACTIVE, out var collection);
        try
        {
            collection.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                collection.Item(i, out var device);
                try
                {
                    if (Read(device, defaultOut) is { } endpoint) outputs.Add(endpoint);
                }
                finally
                {
                    Marshal.ReleaseComObject(device);
                }
            }
        }
        finally
        {
            Marshal.ReleaseComObject(collection);
        }
        outputs.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));

        AudioEndpoint? input = null;
        if (defaultIn is not null && GetDevice(defaultIn) is { } mic)
        {
            try { input = Read(mic, defaultIn); }
            finally { Marshal.ReleaseComObject(mic); }
        }

        Watch(ref _watchedOutput, defaultOut);
        Watch(ref _watchedInput, defaultIn);

        var state = new AudioState(outputs, outputs.FirstOrDefault(o => o.IsDefault), input);
        if (state.SameAs(_state)) return;
        var old = _state;
        _state = state;
        if (old.Output?.Id != state.Output?.Id && old != AudioState.Empty)
            Log.Info($"Audio: default output is now '{state.Output?.Name}'");
        try { Changed?.Invoke(state); }
        catch (Exception ex) { Log.Error("Audio: change handler failed", ex); }
    }

    private static AudioEndpoint? Read(IMMDevice device, string? defaultId)
    {
        device.GetId(out string id);
        string? desc = Wasapi.ReadString(device, Wasapi.PKEY_Device_DeviceDesc);
        string? iface = Wasapi.ReadString(device, Wasapi.PKEY_DeviceInterface_FriendlyName);
        string? friendly = Wasapi.ReadString(device, Wasapi.PKEY_Device_FriendlyName);
        var kind = EndpointNames.Kind(Wasapi.ReadUInt32(device, Wasapi.PKEY_AudioEndpoint_FormFactor));

        float volume = 0;
        bool muted = false;
        try
        {
            var volumeControl = Activate(device);
            try
            {
                volumeControl.GetMasterVolumeLevelScalar(out volume);
                volumeControl.GetMute(out muted);
            }
            finally
            {
                Marshal.ReleaseComObject(volumeControl);
            }
        }
        catch (COMException)
        {
            // Some virtual endpoints have no volume control: show them anyway.
        }

        return new AudioEndpoint(id, EndpointNames.Short(desc, iface, friendly), friendly ?? desc ?? id, kind,
            id == defaultId, (float)Math.Round(volume, 3), muted);
    }

    private void DoSetDefaultOutput(string id)
    {
        _policy ??= (IPolicyConfig)new PolicyConfigClientComObject();
        string NameOf(string? endpoint) => endpoint is null ? "none" : _state.Outputs.FirstOrDefault(o => o.Id == endpoint)?.Name ?? endpoint;
        string name = NameOf(id);
        // What it was before, so a switch can always be undone by hand.
        Log.Info($"Audio: default output was '{NameOf(DefaultId(EDataFlow.Render))}', for calls '{NameOf(DefaultId(EDataFlow.Render, ERole.Communications))}'");
        var sw = Stopwatch.StartNew();
        int console = _policy.SetDefaultEndpoint(id, ERole.Console);
        int multimedia = _policy.SetDefaultEndpoint(id, ERole.Multimedia);
        int communications = SwitchCommunications ? _policy.SetDefaultEndpoint(id, ERole.Communications) : 0;
        Interlocked.Increment(ref _switches);
        if (console != 0 || multimedia != 0 || communications != 0)
        {
            Problem($"switching to '{name}' failed: console=0x{console:X8} multimedia=0x{multimedia:X8} communications=0x{communications:X8}", null);
        }
        else
        {
            Log.Info($"Audio: switched the default output to '{name}' in {sw.ElapsedMilliseconds} ms" +
                     (SwitchCommunications ? " (also for calls)" : ""));
        }
        ScheduleRefresh(TimeSpan.Zero);
    }

    private void ApplyPendingVolumes()
    {
        KeyValuePair<string, float>[] pending;
        lock (_pendingVolumes)
        {
            pending = _pendingVolumes.ToArray();
            _pendingVolumes.Clear();
        }
        foreach (var (id, level) in pending)
            WithVolume(id, v => v.SetMasterVolumeLevelScalar(level, ref _eventContext));
        ScheduleRefresh(TimeSpan.FromMilliseconds(50));
    }

    private void WithVolume(string id, Action<IAudioEndpointVolume> action)
    {
        if (GetDevice(id) is not { } device) return;
        try
        {
            var volume = Activate(device);
            try { action(volume); }
            finally { Marshal.ReleaseComObject(volume); }
        }
        finally
        {
            Marshal.ReleaseComObject(device);
        }
    }

    /// <summary>Follow volume and mute changes (keyboard keys, other apps) on the default endpoints.</summary>
    private void Watch(ref (string Id, IAudioEndpointVolume Volume)? slot, string? id)
    {
        if (slot?.Id == id) return;
        Unwatch(ref slot);
        if (id is null || GetDevice(id) is not { } device) return;
        try
        {
            var volume = Activate(device);
            volume.RegisterControlChangeNotify(_volumeCallback);
            slot = (id, volume);
        }
        catch (Exception ex)
        {
            Problem("could not watch the volume", ex);
        }
        finally
        {
            Marshal.ReleaseComObject(device);
        }
    }

    private void Unwatch(ref (string Id, IAudioEndpointVolume Volume)? slot)
    {
        if (slot is not { } watched) return;
        try { watched.Volume.UnregisterControlChangeNotify(_volumeCallback); }
        catch { /* the device is gone */ }
        Marshal.ReleaseComObject(watched.Volume);
        slot = null;
    }

    private string? DefaultId(EDataFlow flow, ERole role = ERole.Console)
    {
        if (_enumerator is null || _enumerator.GetDefaultAudioEndpoint(flow, role, out var device) != 0 || device is null)
            return null;
        try
        {
            device.GetId(out string id);
            return id;
        }
        finally
        {
            Marshal.ReleaseComObject(device);
        }
    }

    private IMMDevice? GetDevice(string id)
    {
        try
        {
            _enumerator!.GetDevice(id, out var device);
            return device;
        }
        catch (COMException)
        {
            return null; // unplugged meanwhile
        }
    }

    private static IAudioEndpointVolume Activate(IMMDevice device)
    {
        var iid = typeof(IAudioEndpointVolume).GUID;
        device.Activate(ref iid, Wasapi.CLSCTX_ALL, 0, out object instance);
        return (IAudioEndpointVolume)instance;
    }

    private void Problem(string what, Exception? ex)
    {
        Interlocked.Increment(ref _errors);
        string detail = ex is null ? what : $"{what}: {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}";
        _lastProblem = $"{DateTime.Now:HH:mm:ss} {detail}";
        Log.Warn($"Audio: {detail}");
    }

    public void Dispose()
    {
        _stop = true;
        _queue.CompleteAdding();
        if (_thread.IsAlive) _thread.Join(TimeSpan.FromSeconds(2));
    }

    /// <summary>Called by the audio service on its own threads: only schedule, never block.</summary>
    private sealed class NotificationClient(AudioDevices owner) : IMMNotificationClient
    {
        public void OnDeviceStateChanged(string deviceId, uint newState) => Poke();

        public void OnDeviceAdded(string deviceId) => Poke();

        public void OnDeviceRemoved(string deviceId) => Poke();

        public void OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? defaultDeviceId)
        {
            if (role == ERole.Console) Poke();
        }

        public void OnPropertyValueChanged(string deviceId, PropertyKey key)
        {
            // Names and form factors rarely change; most of these are driver chatter.
            if (key.FormatId == Wasapi.PKEY_Device_FriendlyName.FormatId) Poke();
        }

        private void Poke() => owner.Enqueue(() => owner.ScheduleRefresh(RefreshDelay));
    }

    private sealed class VolumeCallback(AudioDevices owner) : IAudioEndpointVolumeCallback
    {
        public int OnNotify(nint notifyData)
        {
            owner.Enqueue(() => owner.ScheduleRefresh(TimeSpan.FromMilliseconds(30)));
            return 0;
        }
    }
}
