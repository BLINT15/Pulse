using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;
using Pulse.Core.Settings;

namespace Pulse.Core.Home;

/// <summary>A command (button or switch) HASS.Agent announced to Home Assistant.</summary>
public sealed record HassAgentCommand(string Id, string Name, string Type, string EntityType);

/// <summary>A sensor HASS.Agent announced (only listed: Pulse does not take sensors over).</summary>
public sealed record HassAgentSensor(string Name, string Type);

/// <summary>What HASS.Agent's configuration says about the connection and its entities.</summary>
public sealed record HassAgentConfig
{
    public string DeviceName { get; init; } = "";
    public bool MqttEnabled { get; init; }
    public string MqttAddress { get; init; } = "";
    public int MqttPort { get; init; } = HomeAssistantSettings.DefaultPort;
    public string MqttUsername { get; init; } = "";
    public string MqttPassword { get; init; } = "";
    public string DiscoveryPrefix { get; init; } = HomeAssistantSettings.DefaultPrefix;
    public string HassUri { get; init; } = "";
    public string HassToken { get; init; } = "";
    public bool Notifications { get; init; }
    public IReadOnlyList<HassAgentCommand> Commands { get; init; } = [];
    public IReadOnlyList<HassAgentSensor> Sensors { get; init; } = [];
}

/// <summary>The settings after taking over, the secrets to keep, and what was or was not taken over (names, for the user).</summary>
/// <summary>HASS.Agent's quick actions as home hotkeys, and the ones that could not be taken over (why, for the user).</summary>
public sealed record HassAgentQuickActions(IReadOnlyList<HomeHotkey> Hotkeys, IReadOnlyList<string> Skipped);

public sealed record HassAgentTakeover(
    HomeAssistantSettings Settings,
    string? MqttPassword,
    string? Token,
    IReadOnlyList<string> TakenOver,
    IReadOnlyList<string> Skipped);

/// <summary>
/// Reads the configuration of HASS.Agent (LAB02 Research's Windows companion for Home Assistant)
/// so Pulse can take its place: the same broker, device name, serial number and button ids, so
/// Home Assistant sees the same device and the same entities. Reading only: HASS.Agent's files
/// are never changed.
/// </summary>
public static class HassAgentImport
{
    /// <summary>HASS.Agent names its device "hass.agent-{device name}" in Home Assistant.</summary>
    public const string DeviceIdentifierPrefix = "hass.agent-";

    public static string ConfigFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LAB02 Research", "HASS.Agent", "config");

    private const string SerialKey = @"HKEY_CURRENT_USER\SOFTWARE\LAB02Research\HASSAgent";

    /// <summary>Null when HASS.Agent's settings are not there.</summary>
    public static HassAgentConfig? Read(string folder)
    {
        string settings = Path.Combine(folder, "appsettings.json");
        if (!File.Exists(settings)) return null;
        string? commands = TryRead(Path.Combine(folder, "commands.json"));
        string? sensors = TryRead(Path.Combine(folder, "sensors.json"));
        return Parse(File.ReadAllText(settings), commands, sensors, Environment.MachineName);
    }

    /// <summary>The serial number HASS.Agent identified the device with (registry), or null.</summary>
    public static string? ReadSerialNumber()
    {
        try { return Registry.GetValue(SerialKey, "DeviceSerialNumber", null) as string is { Length: > 0 } s ? s.Trim() : null; }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException) { return null; }
    }

    /// <summary>HASS.Agent runs now (it would fight Pulse over the same device in Home Assistant).</summary>
    public static bool IsRunning()
    {
        var processes = Process.GetProcessesByName("HASS.Agent");
        foreach (var p in processes) p.Dispose();
        return processes.Length > 0;
    }

    /// <summary>HASS.Agent's quick actions (quickactions.json), or null when there are none.</summary>
    public static HassAgentQuickActions? ReadQuickActions(string folder)
    {
        string path = Path.Combine(folder, "quickactions.json");
        return File.Exists(path) ? ParseQuickActions(File.ReadAllText(path)) : null;
    }

    /// <summary>
    /// The quick actions that had a hotkey, as home hotkeys: "Control, Alt + NumPad1" becomes
    /// Ctrl+Alt+NumPad1, the domain and entity become an entity id, Toggle/On/Off/Open/Close/Stop
    /// the matching action. Whether the entity still exists is for the settings page to tell.
    /// </summary>
    public static HassAgentQuickActions ParseQuickActions(string json)
    {
        var hotkeys = new List<HomeHotkey>();
        var skipped = new List<string>();
        foreach (var item in Items(json))
        {
            string domain = SnakeCase(Str(item, "Domain"));
            string entity = Str(item, "Entity").ToLowerInvariant();
            string id = entity.Contains('.') ? entity : $"{domain}.{entity}";
            string label = id.Length > 1 ? id : "(üres)";
            string keyText = Str(item, "HotKey");
            if (!Bool(item, "HotKeyEnabled") || keyText.Length == 0)
            {
                skipped.Add($"{label}: nincs gyorsbillentyűje");
                continue;
            }
            if (HotkeyFrom(keyText) is not { } key)
            {
                skipped.Add($"{label}: a(z) „{keyText}” billentyűt a Pulse nem ismeri");
                continue;
            }
            HomeAction? action = Str(item, "Action").ToLowerInvariant() switch
            {
                "toggle" => HomeAction.Toggle,
                "on" => HomeAction.TurnOn,
                "off" => HomeAction.TurnOff,
                "open" => HomeAction.Open,
                "close" => HomeAction.Close,
                "stop" => HomeAction.Stop,
                "press" or "activate" or "run" => HomeAction.Run,
                _ => null,
            };
            if (action is not { } a || !HomeActions.For(HaState.DomainOf(id)).Contains(a))
            {
                skipped.Add($"{label}: a(z) „{Str(item, "Action")}” műveletet a Pulse nem tudja");
                continue;
            }
            hotkeys.Add(new HomeHotkey { Hotkey = key, EntityId = HaState.IsEntityId(id) ? id : "", Action = a });
        }
        return new HassAgentQuickActions(hotkeys, skipped);
    }

    /// <summary>HASS.Agent writes hotkeys as "Control, Alt + NumPad1" (WinForms key names).</summary>
    internal static string? HotkeyFrom(string text)
    {
        int plus = text.LastIndexOf('+');
        string keyName = (plus >= 0 ? text[(plus + 1)..] : text).Trim();
        var parts = new List<string>();
        foreach (var m in (plus >= 0 ? text[..plus] : "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string? mod = m.ToLowerInvariant() switch
            {
                "control" or "ctrl" => "Ctrl",
                "alt" => "Alt",
                "shift" => "Shift",
                "win" or "lwin" or "rwin" or "windows" => "Win",
                _ => null,
            };
            if (mod is null) return null;
            parts.Add(mod);
        }
        string key = keyName switch
        {
            "Return" => "Enter",
            "Prior" => "PageUp",
            "Next" => "PageDown",
            "Back" => "Backspace",
            "Escape" => "Esc",
            ['D', >= '0' and <= '9'] => keyName[1..],
            _ => keyName,
        };
        parts.Add(key);
        return Input.Hotkey.TryParse(string.Join("+", parts), out var hotkey) ? hotkey.Value.ToString() : null;
    }

    private static string SnakeCase(string name)
    {
        var sb = new System.Text.StringBuilder(name.Length + 4);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (char.IsUpper(c) && i > 0 && name[i - 1] != '_') sb.Append('_');
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    public static HassAgentConfig Parse(string appSettingsJson, string? commandsJson, string? sensorsJson, string machineName)
    {
        using var doc = JsonDocument.Parse(appSettingsJson, Options);
        var s = doc.RootElement;
        string device = Str(s, "DeviceName");
        var result = new HassAgentConfig
        {
            DeviceName = HaDiscovery.SafeDeviceName(device.Length > 0 ? device : machineName),
            MqttEnabled = Bool(s, "MqttEnabled"),
            MqttAddress = Str(s, "MqttAddress"),
            MqttPort = Int(s, "MqttPort") is > 0 and <= 65535 and var port ? port : HomeAssistantSettings.DefaultPort,
            MqttUsername = Str(s, "MqttUsername"),
            MqttPassword = Str(s, "MqttPassword"),
            DiscoveryPrefix = Str(s, "MqttDiscoveryPrefix") is { Length: > 0 } prefix ? prefix : HomeAssistantSettings.DefaultPrefix,
            HassUri = Str(s, "HassUri").TrimEnd('/'),
            HassToken = Str(s, "HassToken"),
            Notifications = Bool(s, "NotificationsEnabled"),
        };

        var commands = new List<HassAgentCommand>();
        foreach (var c in Items(commandsJson))
        {
            string id = Str(c, "Id"), name = Str(c, "Name");
            if (id.Length == 0 || name.Length == 0) continue;
            commands.Add(new HassAgentCommand(id, name, Str(c, "Type"), Str(c, "EntityType") is { Length: > 0 } type ? type.ToLowerInvariant() : "button"));
        }
        var sensors = new List<HassAgentSensor>();
        foreach (var c in Items(sensorsJson))
            if (Str(c, "Name") is { Length: > 0 } name) sensors.Add(new HassAgentSensor(name, Str(c, "Type")));
        return result with { Commands = commands, Sensors = sensors };
    }

    /// <summary>The kind of button a HASS.Agent command type is, if Pulse has it.</summary>
    public static HaCommandKind? KindOf(string type) => type switch
    {
        "SleepCommand" => HaCommandKind.Sleep,
        "ShutdownCommand" => HaCommandKind.Shutdown,
        "RestartCommand" => HaCommandKind.Restart,
        "LockCommand" => HaCommandKind.Lock,
        _ => null,
    };

    /// <summary>
    /// Pulse's Home Assistant settings with HASS.Agent's connection, device and the buttons Pulse
    /// has (same ids and names); the others are listed as skipped. Turns the connection on.
    /// </summary>
    public static HassAgentTakeover Apply(HomeAssistantSettings current, HassAgentConfig config, string? serialNumber)
    {
        var taken = new List<string>();
        var skipped = new List<string>();
        var commands = current.Normalized().Commands.ToList();
        var kinds = new HashSet<HaCommandKind>();
        foreach (var c in config.Commands)
        {
            if (KindOf(c.Type) is not { } kind || c.EntityType is not ("button" or "switch"))
            {
                skipped.Add($"{c.Name} ({c.Type})");
                continue;
            }
            if (!kinds.Add(kind))
            {
                skipped.Add($"{c.Name} ({c.Type}, a second one)");
                continue;
            }
            int i = commands.FindIndex(x => x.Kind == kind);
            commands[i] = new HaCommand { Kind = kind, Enabled = true, Id = c.Id, Name = c.Name, EntityType = c.EntityType };
            taken.Add(c.Name);
        }
        foreach (var sensor in config.Sensors) skipped.Add($"{sensor.Name} ({sensor.Type})");

        var settings = current with
        {
            Enabled = true,
            Broker = config.MqttAddress,
            Port = config.MqttPort,
            Username = config.MqttUsername,
            DeviceName = config.DeviceName,
            DeviceIdentifier = DeviceIdentifierPrefix + config.DeviceName,
            DiscoveryPrefix = config.DiscoveryPrefix,
            SerialNumber = serialNumber ?? current.SerialNumber,
            Url = config.HassUri.Length > 0 ? config.HassUri : current.Url,
            Notifications = config.Notifications,
            Commands = [.. commands],
        };
        return new HassAgentTakeover(settings.Normalized(),
            config.MqttPassword.Length > 0 ? config.MqttPassword : null,
            config.HassToken.Length > 0 ? config.HassToken : null,
            taken, skipped);
    }

    private static readonly JsonDocumentOptions Options = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    private static string? TryRead(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    private static List<JsonElement> Items(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        using var doc = JsonDocument.Parse(json, Options);
        return doc.RootElement.ValueKind == JsonValueKind.Array ? [.. doc.RootElement.EnumerateArray().Select(e => e.Clone())] : [];
    }

    private static JsonElement? Get(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        foreach (var p in e.EnumerateObject())
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p.Value;
        return null;
    }

    private static string Str(JsonElement e, string name) =>
        Get(e, name) is { ValueKind: JsonValueKind.String } v ? (v.GetString() ?? "").Trim() : "";

    private static bool Bool(JsonElement e, string name) => Get(e, name) is { ValueKind: JsonValueKind.True };

    private static int Int(JsonElement e, string name) =>
        Get(e, name) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out int i) ? i : 0;
}
