namespace Pulse.Core.Settings;

/// <summary>What a button in Home Assistant does on the PC.</summary>
public enum HaCommandKind { Sleep, Shutdown, Restart, Lock }

/// <summary>
/// One button in Home Assistant. Taken over from HASS.Agent its unique id and name stay as they
/// were, so Home Assistant keeps the entity (its entity id, dashboards and automations).
/// </summary>
public sealed record HaCommand
{
    public HaCommandKind Kind { get; init; }
    public bool Enabled { get; init; } = true;

    /// <summary>The entity's unique id in Home Assistant; filled in when the connection is first set up.</summary>
    public string Id { get; init; } = "";

    /// <summary>The entity's name, also its topic level; empty: Pulse's own name.</summary>
    public string Name { get; init; } = "";

    /// <summary>"button" or "switch" (HASS.Agent let a command be either).</summary>
    public string EntityType { get; init; } = "button";
}

/// <summary>Pulse's own values in Home Assistant, each one on or off.</summary>
public sealed record HaSensorSettings
{
    public bool Cpu { get; init; } = true;
    public bool Gpu { get; init; } = true;
    public bool Memory { get; init; } = true;
    public bool MouseBattery { get; init; } = true;
    public bool HeadsetBattery { get; init; } = true;
    public bool Media { get; init; } = true;
}

/// <summary>
/// The connection to Home Assistant through its MQTT broker (and, for the events of notification
/// buttons, its API). The broker password and the API token are not here: they are kept
/// encrypted apart from the settings (see SecretStore).
/// </summary>
public sealed record HomeAssistantSettings
{
    public const int DefaultPort = 1883;
    public const string DefaultPrefix = "homeassistant";

    public bool Enabled { get; init; }

    /// <summary>The broker's address (host name or IP), without the port.</summary>
    public string Broker { get; init; } = "";

    public int Port { get; init; } = DefaultPort;
    public string Username { get; init; } = "";

    /// <summary>The device's name in Home Assistant and in the topics; empty: the computer's name.</summary>
    public string DeviceName { get; init; } = "";

    /// <summary>Home Assistant's identifier of the device; empty: "pulse-{device}" (taken over: HASS.Agent's).</summary>
    public string DeviceIdentifier { get; init; } = "";

    public string DiscoveryPrefix { get; init; } = DefaultPrefix;

    /// <summary>Identifies the device to the HASS.Agent integration (its notify service); taken over or made up.</summary>
    public string SerialNumber { get; init; } = "";

    public string ClientId { get; init; } = "";

    /// <summary>Home Assistant's address for its API ("http://homeassistant.local:8123"); optional.</summary>
    public string Url { get; init; } = "";

    /// <summary>Show the notifications Home Assistant sends.</summary>
    public bool Notifications { get; init; } = true;

    public HaCommand[] Commands { get; init; } = DefaultCommands();

    /// <summary>A select in Home Assistant that switches the PC's sound output.</summary>
    public bool AudioOutput { get; init; } = true;

    public HaSensorSettings Sensors { get; init; } = new();

    public static HaCommand[] DefaultCommands() =>
    [
        new() { Kind = HaCommandKind.Sleep },
        new() { Kind = HaCommandKind.Shutdown },
        new() { Kind = HaCommandKind.Restart, Enabled = false },
        new() { Kind = HaCommandKind.Lock, Enabled = false },
    ];

    /// <summary>Set up enough to try connecting (the password may be empty: some brokers take anyone).</summary>
    public bool CanConnect => Enabled && Broker.Length > 0;

    public HaCommand Command(HaCommandKind kind) => Commands.FirstOrDefault(c => c.Kind == kind) ?? new HaCommand { Kind = kind, Enabled = false };

    /// <summary>Cleans up what a hand-edited file could get wrong. Invents nothing (see <see cref="WithIdentity"/>).</summary>
    public HomeAssistantSettings Normalized()
    {
        var commands = new List<HaCommand>();
        foreach (var kind in Enum.GetValues<HaCommandKind>())
        {
            var c = (Commands ?? []).FirstOrDefault(x => x is not null && x.Kind == kind)
                    ?? DefaultCommands().First(x => x.Kind == kind) with { Enabled = false };
            commands.Add(c with
            {
                Id = (c.Id ?? "").Trim(),
                Name = (c.Name ?? "").Trim(),
                EntityType = c.EntityType is "switch" ? "switch" : "button",
            });
        }
        bool sameCommands = Commands is not null && Commands.SequenceEqual(commands);
        string prefix = (DiscoveryPrefix ?? "").Trim().Trim('/');
        return this with
        {
            Broker = (Broker ?? "").Trim(),
            Port = Port is > 0 and <= 65535 ? Port : DefaultPort,
            Username = (Username ?? "").Trim(),
            DeviceName = (DeviceName ?? "").Trim(),
            DeviceIdentifier = (DeviceIdentifier ?? "").Trim(),
            DiscoveryPrefix = prefix.Length == 0 || prefix.Contains('+') || prefix.Contains('#') ? DefaultPrefix : prefix,
            SerialNumber = (SerialNumber ?? "").Trim(),
            ClientId = (ClientId ?? "").Trim(),
            Url = (Url ?? "").Trim().TrimEnd('/'),
            Commands = sameCommands ? Commands! : [.. commands],
            Sensors = Sensors ?? new(),
        };
    }

    /// <summary>
    /// Fills in the ids Home Assistant must see the same every time: serial number, client id and
    /// the buttons' unique ids. Called (and saved) once, before the first connection.
    /// </summary>
    public HomeAssistantSettings WithIdentity()
    {
        var s = Normalized();
        bool missing = s.SerialNumber.Length == 0 || s.ClientId.Length == 0 || s.Commands.Any(c => c.Id.Length == 0);
        if (!missing) return s;
        return s with
        {
            SerialNumber = s.SerialNumber.Length > 0 ? s.SerialNumber : Guid.NewGuid().ToString(),
            ClientId = s.ClientId.Length > 0 ? s.ClientId : "pulse-" + Guid.NewGuid().ToString("N")[..8],
            Commands = [.. s.Commands.Select(c => c.Id.Length > 0 ? c : c with { Id = Guid.NewGuid().ToString() })],
        };
    }
}
