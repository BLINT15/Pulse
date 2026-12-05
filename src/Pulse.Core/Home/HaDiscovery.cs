using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Pulse.Core.Home;

/// <summary>The Home Assistant entity kinds Pulse publishes.</summary>
public enum HaDomain { Button, Switch, Sensor, Select }

/// <summary>The device the entities belong to in Home Assistant.</summary>
public sealed record HaDevice(string Name, string Identifier, string Manufacturer, string Model, string SwVersion);

/// <summary>One entity, as announced through MQTT discovery.</summary>
public sealed record HaEntity
{
    public required HaDomain Domain { get; init; }

    /// <summary>The topic level of the entity (only letters, digits, '_' and '-').</summary>
    public required string ObjectId { get; init; }

    /// <summary>Home Assistant keeps the entity (and its entity id) by this.</summary>
    public required string UniqueId { get; init; }

    public required string Name { get; init; }
    public string? Icon { get; init; }
    public string? Unit { get; init; }
    public string? DeviceClass { get; init; }
    public string? StateClass { get; init; }

    /// <summary>The choices of a select.</summary>
    public IReadOnlyList<string>? Options { get; init; }

    /// <summary>Has a JSON attributes topic.</summary>
    public bool HasAttributes { get; init; }

    public bool HasState => Domain is HaDomain.Sensor or HaDomain.Select or HaDomain.Switch;
    public bool HasCommand => Domain is HaDomain.Button or HaDomain.Switch or HaDomain.Select;
}

/// <summary>
/// The topics of one device. The scheme is HASS.Agent's, so the entities it announced keep
/// working when Pulse takes them over: "{prefix}/{domain}/{device}/{object id}/config|state|set",
/// availability "{prefix}/sensor/{device}/availability", and the "hass.agent/…" topics its
/// Home Assistant integration uses for the device and its notifications.
/// </summary>
public sealed class HaTopics(string prefix, string device)
{
    public string Prefix { get; } = prefix;
    public string Device { get; } = device;

    public string Availability => $"{Prefix}/sensor/{Device}/availability";
    public string Config(HaEntity e) => Base(e) + "/config";
    public string State(HaEntity e) => Base(e) + "/state";
    public string Command(HaEntity e) => Base(e) + "/set";
    public string Attributes(HaEntity e) => Base(e) + "/attributes";

    /// <summary>Every discovery config of this device on the broker (Pulse's and anything left from before).</summary>
    public string ConfigFilter => $"{Prefix}/+/{Device}/+/config";

    /// <summary>Home Assistant says "online" here when it starts.</summary>
    public string HaStatus => $"{Prefix}/status";

    /// <summary>The device's card for the HASS.Agent integration (which offers notifications through it).</summary>
    public string Announcement => $"hass.agent/devices/{Device}";

    public string Notifications => $"hass.agent/notifications/{Device}";
    public string NotificationActions => $"hass.agent/notifications/{Device}/actions";

    public static string DomainName(HaDomain domain) => domain.ToString().ToLowerInvariant();

    /// <summary>"{prefix}/{domain}/{device}/{object id}/config" of this device: the domain and object id.</summary>
    public (string Domain, string ObjectId)? ParseConfig(string topic)
    {
        var parts = topic.Split('/');
        if (parts.Length != 5 || parts[4] != "config" || parts[0] != Prefix || parts[2] != Device) return null;
        return (parts[1], parts[3]);
    }

    private string Base(HaEntity e) => $"{Prefix}/{DomainName(e.Domain)}/{Device}/{e.ObjectId}";
}

/// <summary>MQTT discovery payloads for Home Assistant. Pure.</summary>
public static class HaDiscovery
{
    public const string Online = "online";
    public const string Offline = "offline";
    public const string Press = "PRESS";

    /// <summary>What Home Assistant reads as "no value" for a sensor.</summary>
    public const string NoValue = "None";

    private static readonly JsonWriterOptions Writer = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// HASS.Agent's rule for the device name in topics: anything but letters, digits, '_', '-' and
    /// white space becomes '_', then the spaces go.
    /// </summary>
    public static string SafeDeviceName(string name) => Regex.Replace(name.Trim(), @"[^a-zA-Z0-9_\-\s]", "_").Replace(" ", "");

    /// <summary>HASS.Agent's rule for an entity's topic level: anything but letters, digits, '_' and '-' becomes '_'.</summary>
    public static string ObjectId(string name) => Regex.Replace(name, "[^a-zA-Z0-9_-]", "_");

    /// <summary>A button press, or a switch turned on (HASS.Agent also took "on" for a press).</summary>
    public static bool IsPress(string payload) => payload.Trim().ToLowerInvariant() is "press" or "on";

    public static string Config(HaEntity e, HaDevice device, HaTopics topics, string supportUrl)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, Writer))
        {
            w.WriteStartObject();
            w.WriteString("name", e.Name);
            w.WriteString("unique_id", e.UniqueId);
            w.WriteString("availability_topic", topics.Availability);
            if (e.HasState) w.WriteString("state_topic", topics.State(e));
            if (e.HasCommand) w.WriteString("command_topic", topics.Command(e));
            if (e.HasAttributes) w.WriteString("json_attributes_topic", topics.Attributes(e));
            if (e.Domain == HaDomain.Button) w.WriteString("payload_press", Press);
            if (e.Icon is not null) w.WriteString("icon", e.Icon);
            if (e.Unit is not null) w.WriteString("unit_of_measurement", e.Unit);
            if (e.DeviceClass is not null) w.WriteString("device_class", e.DeviceClass);
            if (e.StateClass is not null) w.WriteString("state_class", e.StateClass);
            if (e.Options is not null)
            {
                w.WriteStartArray("options");
                foreach (var option in e.Options) w.WriteStringValue(option);
                w.WriteEndArray();
            }
            w.WriteStartObject("device");
            w.WriteString("name", device.Name);
            w.WriteStartArray("identifiers");
            w.WriteStringValue(device.Identifier);
            w.WriteEndArray();
            w.WriteString("manufacturer", device.Manufacturer);
            w.WriteString("model", device.Model);
            w.WriteString("sw_version", device.SwVersion);
            w.WriteEndObject();
            w.WriteStartObject("origin");
            w.WriteString("name", "Pulse");
            w.WriteString("sw_version", device.SwVersion);
            w.WriteString("support_url", supportUrl);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>
    /// The device card the HASS.Agent integration reads: its serial number identifies the device
    /// (keeping it keeps the integration's entry and its notify service).
    /// </summary>
    public static string Announcement(string serialNumber, HaDevice device, bool notifications)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, Writer))
        {
            w.WriteStartObject();
            w.WriteString("serial_number", serialNumber);
            w.WriteStartObject("device");
            w.WriteString("name", device.Name);
            w.WriteString("identifiers", device.Identifier);
            w.WriteString("manufacturer", device.Manufacturer);
            w.WriteString("model", device.Model);
            w.WriteString("sw_version", device.SwVersion);
            w.WriteEndObject();
            w.WriteStartObject("apis");
            w.WriteBoolean("notifications", notifications);
            w.WriteBoolean("media_player", false);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>The unique id and name of a discovery config found on the broker (null fields when missing).</summary>
    public static (string? UniqueId, string? Name) ReadConfig(byte[] payload)
    {
        if (payload.Length == 0) return (null, null);
        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return (null, null);
            return (Str(doc.RootElement, "unique_id") ?? Str(doc.RootElement, "uniq_id"), Str(doc.RootElement, "name"));
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    /// <summary>The JSON object of an entity's attributes.</summary>
    public static string Attributes(IEnumerable<KeyValuePair<string, object?>> values)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, Writer))
        {
            w.WriteStartObject();
            foreach (var (key, value) in values)
            {
                switch (value)
                {
                    case null: w.WriteNull(key); break;
                    case bool b: w.WriteBoolean(key, b); break;
                    case int i: w.WriteNumber(key, i); break;
                    case double d: w.WriteNumber(key, d); break;
                    default: w.WriteString(key, value.ToString()); break;
                }
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>Home Assistant keeps at most 255 characters of a state.</summary>
    public static string State(string text) => text.Length <= 255 ? text : text[..254] + "…";

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
