using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Pulse.Core;
using Pulse.Core.Home;
using Pulse.Core.Security;
using Pulse.Core.Settings;
using Pulse.Media;
using Pulse.Media.Audio;
using Pulse.Sensors;
using Pulse.Sensors.Peripherals;

namespace Pulse.App.Services;

/// <summary>What the bridge reads from the rest of Pulse and how it shows a notification.</summary>
/// <param name="Battery">"mouse" / "headset": the device's battery, null while its widget is off.</param>
/// <param name="ShowNotification">Any thread: the notification, its image as a local file (or null), and what a button press reports.</param>
internal sealed record HomeAssistantSources(
    SettingsStore Settings,
    SecretStore Secrets,
    AudioDevices Audio,
    SensorService Sensors,
    MediaService Media,
    Func<string, BatteryState?> Battery,
    Action<HaNotification, string?, Action<string>> ShowNotification,
    string Version);

/// <summary>
/// Pulse in Home Assistant, through its MQTT broker, in HASS.Agent's place: the device with its
/// buttons (sleep, shut down, restart, lock), a select for the sound output and Pulse's own values
/// (load, batteries, what is playing); notifications from Home Assistant with their buttons. The
/// topics and ids are HASS.Agent's, so the entities it announced, and the notify service of its
/// Home Assistant integration, carry on. Thread-safe; settings arrive through <see cref="Apply"/>.
/// </summary>
internal sealed class HomeAssistantBridge : IAsyncDisposable
{
    public const string SupportUrl = UpdateService.RepositoryUrl;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly TimeSpan ValuePeriod = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CleanUpDelay = TimeSpan.FromSeconds(3);
    private const long MaxImageBytes = 5 * 1024 * 1024;

    private readonly HomeAssistantSources _sources;
    private readonly SemaphoreSlim _publishing = new(1, 1);
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _sent = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string? UniqueId, string? Name)> _onBroker = new(StringComparer.Ordinal);
    private readonly string _imageCache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pulse", "cache", "notifications");
    private MqttSession? _session;
    private HomeAssistantSettings _settings = new();
    private HaTopics? _topics;
    private Entry[] _entries = [];
    private Timer? _timer;
    private int _syncQueued;
    private int _periodicDue; // 1: the timer fired, the next sync sends the load sensors too
    private bool _suspended;

    /// <summary>One entity: what it is, how to read its state and attributes, what its command does.
    /// A periodic state (the load sensors) is sent on the timer only, not on every other change.</summary>
    private sealed record Entry(HaEntity Entity, Func<string>? State = null, Func<string?>? Attributes = null, Action<string>? Command = null, bool Periodic = false);

    public HomeAssistantBridge(HomeAssistantSources sources)
    {
        _sources = sources;
        sources.Secrets.Changed += name =>
        {
            if (name == SecretStore.MqttPassword && _settings.Enabled) Restart("the broker password changed");
        };
        sources.Audio.Changed += _ => QueueSync();
        sources.Media.Changed += _ => QueueSync();
        _ = Task.Run(CleanImageCache);
    }

    /// <summary>Any thread: connected, waiting, retrying, or the entities changed.</summary>
    public event Action? Changed;

    public MqttSessionState State => _session?.State ?? MqttSessionState.Stopped;

    /// <summary>Why it is not connected (English, for the log and pulsectl).</summary>
    public string? Problem => _session?.Problem;

    public bool BadCredentials => _session?.BadCredentials == true;

    public DateTime? ConnectedSince => _session?.ConnectedSince;

    public int EntityCount { get { lock (_gate) return _entries.Length; } }

    /// <summary>
    /// Entities of this device on the broker that Pulse did not announce: left over from HASS.Agent
    /// (sensors, key-press buttons). Removing them is the user's call (<see cref="RemoveLeftoversAsync"/>).
    /// </summary>
    public IReadOnlyList<(string Topic, string Name)> Leftovers
    {
        get
        {
            lock (_gate)
            {
                if (_topics is null) return [];
                var ours = _entries.Select(e => _topics.Config(e.Entity)).ToHashSet();
                return _onBroker
                    .Where(kv => !ours.Contains(kv.Key) && !IsOurs(kv.Value.UniqueId))
                    .Select(kv => (kv.Key, kv.Value.Name ?? kv.Key))
                    .OrderBy(x => x.Item2, StringComparer.CurrentCulture)
                    .ToList();
            }
        }
    }

    /// <summary>The device name Pulse uses (for the settings and the log).</summary>
    public static string DeviceName(HomeAssistantSettings s) =>
        s.DeviceName.Length > 0 ? HaDiscovery.SafeDeviceName(s.DeviceName) : HaDiscovery.SafeDeviceName(Environment.MachineName);

    /// <summary>Main UI thread: start, stop or reconfigure for these settings.</summary>
    public void Apply(HomeAssistantSettings now)
    {
        if (now.Enabled && !_suspended && now.WithIdentity() != now)
        {
            // Ids Home Assistant must see the same every time: made up and saved once; the change comes back here.
            _sources.Settings.Update(s => s with { HomeAssistant = s.HomeAssistant.WithIdentity() });
            return;
        }
        var old = _settings;
        _settings = now;
        if (!now.CanConnect || _suspended)
        {
            if (_session is not null) _ = StopSessionAsync(now.Enabled ? "not set up" : "turned off");
            return;
        }
        if (_session is null || ConnectionChanged(old, now)) Restart(_session is null ? "starting" : "settings changed");
        else QueueSync();
    }

    /// <summary>The PC goes to sleep: say "offline" now rather than when the broker notices.</summary>
    public void Suspend()
    {
        _suspended = true;
        if (_session is not null) _ = StopSessionAsync("going to sleep");
    }

    public void Resume()
    {
        if (!_suspended) return;
        _suspended = false;
        Apply(_sources.Settings.Current.HomeAssistant);
    }

    /// <summary>Connect now instead of after the pause.</summary>
    public void RetryNow() => _session?.Retry();

    /// <summary>Removes the leftover entities from Home Assistant (empty retained configs).</summary>
    public async Task<int> RemoveLeftoversAsync()
    {
        var leftovers = Leftovers;
        int removed = 0;
        foreach (var (topic, name) in leftovers)
        {
            if (await PublishAsync(new MqttMessage(topic, [], true)))
            {
                removed++;
                Log.Info($"Home Assistant: removed the leftover entity '{name}'");
            }
        }
        return removed;
    }

    public string Describe()
    {
        var s = _settings;
        if (!s.Enabled) return "home assistant: off (settings)";
        string where = $"{s.Broker}:{s.Port} as {DeviceName(s)}";
        string state = State switch
        {
            MqttSessionState.Connected => $"connected to {where} since {ConnectedSince:HH:mm:ss}, {EntityCount} entities, {Leftovers.Count} leftovers",
            MqttSessionState.Waiting => $"waiting ({Problem}) for {where}",
            MqttSessionState.Retrying => $"retrying {where}: {Problem}",
            MqttSessionState.Connecting => $"connecting to {where}",
            _ => _suspended ? "paused while the PC sleeps" : "stopped",
        };
        return $"home assistant: {state}; notifications {(s.Notifications ? "on" : "off")}, api {(s.Url.Length > 0 && _sources.Secrets.Has(SecretStore.HomeAssistantToken) ? "set" : "not set")}";
    }

    public async ValueTask DisposeAsync()
    {
        _timer?.Dispose();
        _timer = null;
        if (_session is { } session) await session.StopAsync(Offline()).ConfigureAwait(false);
    }

    // ---- session --------------------------------------------------------------------------

    private static bool ConnectionChanged(HomeAssistantSettings a, HomeAssistantSettings b) =>
        a.Broker != b.Broker || a.Port != b.Port || a.Username != b.Username || a.ClientId != b.ClientId ||
        a.DeviceName != b.DeviceName || a.DeviceIdentifier != b.DeviceIdentifier || a.DiscoveryPrefix != b.DiscoveryPrefix ||
        a.SerialNumber != b.SerialNumber || a.Notifications != b.Notifications;

    private void Restart(string why) => _ = RestartAsync(why);

    private async Task RestartAsync(string why)
    {
        await StopSessionAsync(why).ConfigureAwait(false);
        var s = _settings;
        if (!s.CanConnect || _suspended) return;
        var topics = new HaTopics(s.DiscoveryPrefix, DeviceName(s));
        string? password = _sources.Secrets.Get(SecretStore.MqttPassword);
        var options = new MqttOptions
        {
            Host = s.Broker,
            Port = s.Port,
            ClientId = s.ClientId,
            Username = s.Username.Length > 0 ? s.Username : null,
            Password = password,
            Will = new MqttMessage(topics.Availability, Encoding.UTF8.GetBytes(HaDiscovery.Offline), true),
        };
        var session = new MqttSession(() => options, (client, ct) => OnConnectedAsync(client, s, topics, ct), () => Blocker(topics.Device));
        session.MessageReceived += message => OnMessage(message, s, topics);
        session.StateChanged += () => Changed?.Invoke();
        lock (_gate)
        {
            _topics = topics;
            _session = session;
        }
        Log.Info($"Home Assistant: {why}; broker {s.Broker}:{s.Port}, device {topics.Device}, prefix {topics.Prefix}");
        session.Start();
        _timer ??= new Timer(_ =>
        {
            Interlocked.Exchange(ref _periodicDue, 1);
            QueueSync();
        }, null, ValuePeriod, ValuePeriod);
    }

    private async Task StopSessionAsync(string why)
    {
        MqttSession? session;
        lock (_gate)
        {
            session = _session;
            _session = null;
        }
        if (session is null) return;
        Log.Info($"Home Assistant: stopping ({why})");
        await session.StopAsync(Offline()).ConfigureAwait(false);
        Changed?.Invoke();
    }

    private MqttMessage? Offline() =>
        _topics is { } t ? new MqttMessage(t.Availability, Encoding.UTF8.GetBytes(HaDiscovery.Offline), true) : null;

    /// <summary>HASS.Agent running with the same device would announce the same entities: wait until it is gone.</summary>
    private static string? Blocker(string device)
    {
        if (!HassAgentImport.IsRunning()) return null;
        var config = TryReadHassAgent();
        return config is null || string.Equals(config.DeviceName, device, StringComparison.OrdinalIgnoreCase)
            ? "HASS.Agent is running with the same device"
            : null;
    }

    private static HassAgentConfig? TryReadHassAgent()
    {
        try { return HassAgentImport.Read(HassAgentImport.ConfigFolder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
    }

    private async Task OnConnectedAsync(MqttClient client, HomeAssistantSettings s, HaTopics topics, CancellationToken ct)
    {
        lock (_gate)
        {
            _sent.Clear();
            _onBroker.Clear();
        }
        // The broker sends what it keeps for these at once: HASS.Agent's old configs among them.
        await client.SubscribeAsync([topics.ConfigFilter, topics.HaStatus, topics.Notifications, $"{topics.Prefix}/+/{topics.Device}/+/set"], ct).ConfigureAwait(false);
        await SyncAsync(m => client.PublishAsync(m, ct), force: true).ConfigureAwait(false);
        await client.PublishAsync(MqttMessage.Of(topics.Availability, HaDiscovery.Online, true), ct).ConfigureAwait(false);
        await client.PublishAsync(MqttMessage.Of(topics.Announcement, HaDiscovery.Announcement(s.SerialNumber, Device(s, topics), s.Notifications), true), ct).ConfigureAwait(false);
        Log.Info($"Home Assistant: announced {EntityCount} entities");
        _ = Task.Delay(CleanUpDelay, ct).ContinueWith(_ => CleanUpAsync(), TaskScheduler.Default);
    }

    /// <summary>
    /// Clears Pulse's own configs that are on the broker but no longer wanted (turned off while
    /// Pulse was not running). Others' configs are left alone (see <see cref="Leftovers"/>).
    /// </summary>
    private async Task CleanUpAsync()
    {
        List<string> stale;
        lock (_gate)
        {
            if (_topics is null) return;
            var current = _entries.Select(e => _topics.Config(e.Entity)).ToHashSet();
            stale = _onBroker.Where(kv => !current.Contains(kv.Key) && IsOurs(kv.Value.UniqueId)).Select(kv => kv.Key).ToList();
        }
        foreach (var topic in stale)
            if (await PublishAsync(new MqttMessage(topic, [], true))) Log.Info($"Home Assistant: removed Pulse's old entity {topic}");
        Changed?.Invoke();
    }

    private bool IsOurs(string? uniqueId) =>
        uniqueId is not null && (uniqueId.StartsWith(OwnIdPrefix(_settings), StringComparison.Ordinal) || _settings.Commands.Any(c => c.Id == uniqueId));

    private static string OwnIdPrefix(HomeAssistantSettings s) => $"pulse_{s.SerialNumber}_";

    private void OnMessage(MqttMessage message, HomeAssistantSettings s, HaTopics topics)
    {
        if (topics.ParseConfig(message.Topic) is not null)
        {
            lock (_gate)
            {
                if (message.Payload.Length == 0) _onBroker.Remove(message.Topic);
                else _onBroker[message.Topic] = HaDiscovery.ReadConfig(message.Payload);
            }
            Changed?.Invoke();
        }
        else if (message.Topic == topics.HaStatus)
        {
            if (message.Text == HaDiscovery.Online)
            {
                Log.Info("Home Assistant: it (re)started; announcing again");
                _ = Task.Run(() => SyncAsync(PublishAsync, force: true));
            }
        }
        else if (message.Topic == topics.Notifications)
        {
            if (!s.Notifications) return;
            if (HaNotification.Parse(message.Payload) is { } notification) _ = Task.Run(() => ShowAsync(notification, s, topics));
            else Log.Warn($"Home Assistant: a notification Pulse could not read ({message.Payload.Length} bytes)");
        }
        else
        {
            Entry? entry;
            lock (_gate) entry = _entries.FirstOrDefault(e => e.Command is not null && topics.Command(e.Entity) == message.Topic);
            if (entry is null) return;
            Log.Info($"Home Assistant: '{message.Text}' for {entry.Entity.Name}");
            try { entry.Command!(message.Text); }
            catch (Exception ex) { Log.Error($"Home Assistant: {entry.Entity.Name} failed", ex); }
        }
    }

    // ---- publishing -----------------------------------------------------------------------

    private Task<bool> PublishAsync(MqttMessage message) => _session?.PublishAsync(message) ?? Task.FromResult(false);

    private void QueueSync()
    {
        if (State != MqttSessionState.Connected || Interlocked.Exchange(ref _syncQueued, 1) != 0) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(300).ConfigureAwait(false); // a burst of changes, one round
            Interlocked.Exchange(ref _syncQueued, 0);
            await SyncAsync(async m => { if (!await PublishAsync(m)) throw new IOException("not connected"); }, force: false).ConfigureAwait(false);
        });
    }

    /// <summary>
    /// Publishes what differs from what was sent (everything when forced): configs, states and
    /// attributes; configs of entities that went away are cleared.
    /// </summary>
    private async Task SyncAsync(Func<MqttMessage, Task> send, bool force)
    {
        await _publishing.WaitAsync().ConfigureAwait(false);
        try
        {
            var s = _settings;
            var topics = _topics;
            if (topics is null) return;
            var device = Device(s, topics);
            var entries = BuildEntries(s);
            bool periodic = Interlocked.Exchange(ref _periodicDue, 0) == 1 || force;
            Entry[] previous;
            lock (_gate)
            {
                previous = _entries;
                _entries = entries;
            }
            var current = entries.Select(e => topics.Config(e.Entity)).ToHashSet();
            foreach (var gone in previous.Select(e => topics.Config(e.Entity)).Where(t => !current.Contains(t)))
            {
                await send(new MqttMessage(gone, [], true)).ConfigureAwait(false);
                lock (_gate) _sent.Remove(gone);
            }
            foreach (var e in entries)
            {
                await SendIfChanged(send, topics.Config(e.Entity), HaDiscovery.Config(e.Entity, device, topics, SupportUrl), force).ConfigureAwait(false);
                if (e.State is not null && (periodic || !e.Periodic || !HasValue(topics.State(e.Entity))))
                    await SendIfChanged(send, topics.State(e.Entity), HaDiscovery.State(e.State()), force).ConfigureAwait(false);
                if (e.Attributes?.Invoke() is { } attributes) await SendIfChanged(send, topics.Attributes(e.Entity), attributes, force).ConfigureAwait(false);
            }
            if (previous.Length != entries.Length) Changed?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            // the connection went; the next one sends everything again
        }
        catch (Exception ex)
        {
            Log.Error("Home Assistant: publishing failed", ex);
        }
        finally
        {
            _publishing.Release();
        }
    }

    /// <summary>Whether a real value went out on this topic (not none: a sensor read too early).</summary>
    private bool HasValue(string topic)
    {
        lock (_gate) return _sent.TryGetValue(topic, out var last) && last != HaDiscovery.NoValue;
    }

    private async Task SendIfChanged(Func<MqttMessage, Task> send, string topic, string payload, bool force)
    {
        lock (_gate)
            if (!force && _sent.TryGetValue(topic, out var last) && last == payload) return;
        await send(MqttMessage.Of(topic, payload, retain: true)).ConfigureAwait(false);
        lock (_gate) _sent[topic] = payload;
    }

    private HaDevice Device(HomeAssistantSettings s, HaTopics topics) => new(
        topics.Device,
        s.DeviceIdentifier.Length > 0 ? s.DeviceIdentifier : "pulse-" + topics.Device,
        "Pulse",
        $"Windows {Environment.OSVersion.Version}",
        _sources.Version);

    // ---- entities -------------------------------------------------------------------------

    private Entry[] BuildEntries(HomeAssistantSettings s)
    {
        var list = new List<Entry>();
        string own = OwnIdPrefix(s);

        foreach (var c in s.Commands.Where(c => c.Enabled && c.Id.Length > 0))
        {
            bool isSwitch = c.EntityType == "switch";
            var kind = c.Kind;
            list.Add(new Entry(
                new HaEntity
                {
                    Domain = isSwitch ? HaDomain.Switch : HaDomain.Button,
                    ObjectId = c.Name.Length > 0 ? HaDiscovery.ObjectId(c.Name) : "pulse_" + kind.ToString().ToLowerInvariant(),
                    UniqueId = c.Id,
                    Name = c.Name.Length > 0 ? c.Name : PowerActions.Label(kind),
                    Icon = PowerActions.Icon(kind),
                },
                State: isSwitch ? () => "OFF" : null,
                Command: payload => { if (HaDiscovery.IsPress(payload)) PowerActions.Run(kind); }));
        }

        if (s.AudioOutput)
        {
            var outputs = OutputChoices();
            if (outputs.Count > 0)
            {
                list.Add(new Entry(
                    new HaEntity
                    {
                        Domain = HaDomain.Select, ObjectId = "pulse_audio_output", UniqueId = own + "audio_output",
                        Name = "Hangkimenet", Icon = "mdi:speaker", Options = outputs.Select(o => o.Option).ToList(),
                    },
                    State: () => OutputChoices().FirstOrDefault(o => o.Endpoint.IsDefault).Option ?? HaDiscovery.NoValue,
                    Command: option =>
                    {
                        var target = OutputChoices().FirstOrDefault(o => o.Option == option.Trim());
                        if (target.Endpoint is null) Log.Warn($"Home Assistant: no sound output called '{option}'");
                        else _sources.Audio.SetDefaultOutput(target.Endpoint.Id);
                    }));
            }
        }

        var sensors = s.Sensors;
        if (sensors.Cpu)
            list.Add(Percent(own + "cpu", "pulse_cpu", "CPU terhelés", "mdi:cpu-64-bit", () => _sources.Sensors.Latest?.Cpu?.TotalPercent));
        if (sensors.Gpu)
            list.Add(Percent(own + "gpu", "pulse_gpu", "GPU terhelés", "mdi:expansion-card", () => _sources.Sensors.Latest?.Gpu?.UtilizationPercent));
        if (sensors.Memory)
            list.Add(Percent(own + "memory", "pulse_memory", "Memória", "mdi:memory", () => _sources.Sensors.Latest?.Memory?.UsedPercent));
        if (sensors.MouseBattery) list.Add(BatteryEntry(own, "mouse", "Egér akkumulátor"));
        if (sensors.HeadsetBattery) list.Add(BatteryEntry(own, "headset", "Fejhallgató akkumulátor"));
        if (sensors.Media)
        {
            list.Add(new Entry(
                new HaEntity { Domain = HaDomain.Sensor, ObjectId = "pulse_media", UniqueId = own + "media", Name = "Most szól", Icon = "mdi:music", HasAttributes = true },
                State: () => _sources.Media.Current is { } m && (m.Title.Length > 0 || m.Artist.Length > 0)
                    ? (m.Artist.Length > 0 && m.Title.Length > 0 ? $"{m.Artist} – {m.Title}" : m.Title + m.Artist)
                    : HaDiscovery.NoValue,
                Attributes: () =>
                {
                    var m = _sources.Media.Current;
                    return HaDiscovery.Attributes(
                    [
                        new("title", m?.Title), new("artist", m?.Artist), new("album", m?.Album),
                        new("app", m?.AppName), new("playing", m?.IsPlaying ?? false),
                    ]);
                }));
        }
        return [.. list];
    }

    private static Entry Percent(string uniqueId, string objectId, string name, string icon, Func<double?> value) => new(
        new HaEntity { Domain = HaDomain.Sensor, ObjectId = objectId, UniqueId = uniqueId, Name = name, Icon = icon, Unit = "%", StateClass = "measurement" },
        State: () => value() is { } v && double.IsFinite(v) ? Math.Round(v).ToString(System.Globalization.CultureInfo.InvariantCulture) : HaDiscovery.NoValue,
        Periodic: true);

    private Entry BatteryEntry(string own, string id, string name) => new(
        new HaEntity
        {
            Domain = HaDomain.Sensor, ObjectId = $"pulse_{id}_battery", UniqueId = $"{own}{id}_battery", Name = name,
            Unit = "%", DeviceClass = "battery", StateClass = "measurement", HasAttributes = true,
        },
        State: () => _sources.Battery(id)?.Battery is { } b ? b.Percent.ToString(System.Globalization.CultureInfo.InvariantCulture) : HaDiscovery.NoValue,
        Attributes: () =>
        {
            var state = _sources.Battery(id);
            return HaDiscovery.Attributes(
            [
                new("device", state?.Name), new("online", state?.Online ?? false),
                new("charging", state?.Battery?.Charge == ChargeState.Charging),
                new("read_at", state?.ReadAt?.ToString("s")),
            ]);
        });

    /// <summary>The outputs offered in Home Assistant (those shown in the sound panel), with unique names.</summary>
    private List<(string Option, AudioEndpoint Endpoint)> OutputChoices()
    {
        var hidden = _sources.Settings.Current.Audio.HiddenOutputs;
        var outputs = _sources.Audio.Current.Outputs.Where(o => o.IsDefault || !hidden.Contains(o.Id)).ToList();
        var result = new List<(string, AudioEndpoint)>();
        foreach (var o in outputs)
        {
            string option = outputs.Count(x => x.Name == o.Name) > 1 ? o.FullName : o.Name;
            string unique = option;
            for (int i = 2; result.Any(r => r.Item1 == unique); i++) unique = $"{option} ({i})";
            result.Add((unique, o));
        }
        return result;
    }

    // ---- notifications --------------------------------------------------------------------

    private async Task ShowAsync(HaNotification notification, HomeAssistantSettings s, HaTopics topics)
    {
        string? image = notification.Image is { } url ? await DownloadImageAsync(url, s).ConfigureAwait(false) : null;
        Log.Info($"Home Assistant: notification '{notification.Title}' ({notification.Actions.Count} buttons{(image is null ? "" : ", image")})");
        _sources.ShowNotification(notification, image, action => _ = ReportActionAsync(action, s, topics));
    }

    /// <summary>A notification button was pressed: on the MQTT actions topic, and as a Home Assistant event when the API is set.</summary>
    private async Task ReportActionAsync(string action, HomeAssistantSettings s, HaTopics topics)
    {
        Log.Info($"Home Assistant: notification button '{action}' pressed");
        bool sent = await PublishAsync(MqttMessage.Of(topics.NotificationActions, HaNotification.ActionReply(action), retain: false)).ConfigureAwait(false);
        string? token = _sources.Secrets.Get(SecretStore.HomeAssistantToken);
        if (s.Url.Length == 0 || string.IsNullOrEmpty(token))
        {
            if (!sent) Log.Warn("Home Assistant: the button press could not be reported (no connection, no API)");
            return;
        }
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{s.Url}/api/events/hass_agent_notifications")
            {
                Content = new StringContent(HaNotification.ActionEvent(topics.Device, action), Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await Http.SendAsync(request).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) Log.Warn($"Home Assistant: the API answered {(int)response.StatusCode} to the button event");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Log.Warn($"Home Assistant: the button event did not reach the API ({ex.Message})");
        }
    }

    /// <summary>
    /// Windows shows only local images in a notification: the picture is fetched first. A path
    /// ("/api/camera_proxy/…") is Home Assistant's, asked for with the token.
    /// </summary>
    private async Task<string?> DownloadImageAsync(string url, HomeAssistantSettings s)
    {
        try
        {
            string? token = null;
            if (url.StartsWith('/'))
            {
                if (s.Url.Length == 0) return null;
                url = s.Url + url;
                token = _sources.Secrets.Get(SecretStore.HomeAssistantToken);
            }
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return null;
            if (s.Url.Length > 0 && url.StartsWith(s.Url, StringComparison.OrdinalIgnoreCase))
                token ??= _sources.Secrets.Get(SecretStore.HomeAssistantToken);

            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (!string.IsNullOrEmpty(token)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxImageBytes) return null;
            string extension = response.Content.Headers.ContentType?.MediaType switch
            {
                "image/png" => ".png",
                "image/gif" => ".gif",
                "image/jpeg" or "image/jpg" => ".jpg",
                _ => Path.GetExtension(uri.AbsolutePath) is { Length: > 1 and <= 5 } e ? e : ".jpg",
            };
            Directory.CreateDirectory(_imageCache);
            string file = Path.Combine(_imageCache, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url)))[..16] + extension);
            await using (var target = File.Create(file))
            await using (var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > MaxImageBytes) return null;
                    await target.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
                }
            }
            return file;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Home Assistant: the notification's image could not be fetched ({ex.Message})");
            return null;
        }
    }

    private void CleanImageCache()
    {
        try
        {
            if (!Directory.Exists(_imageCache)) return;
            foreach (var file in Directory.EnumerateFiles(_imageCache))
                if (File.GetLastWriteTime(file) < DateTime.Now.AddDays(-1)) File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* next time */ }
    }
}
