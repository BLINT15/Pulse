using System.Text.Json;

namespace Pulse.Core.Home;

/// <summary>A button on a notification: the action reported back when pressed, and its label.</summary>
public sealed record HaNotificationAction(string Action, string Title);

/// <summary>
/// A notification Home Assistant sends to the PC, in the HASS.Agent integration's format:
/// {"message", "title", "data": {"duration", "image", "icon_url", "actions": [{"action", "title"}]}}.
/// </summary>
public sealed record HaNotification(string Title, string Message, string? Image, string? Icon, int? DurationSeconds, IReadOnlyList<HaNotificationAction> Actions)
{
    public const int MaxActions = 5; // what a Windows notification can show

    /// <summary>Null when the payload is not such a notification (no message and no title).</summary>
    public static HaNotification? Parse(byte[] payload)
    {
        if (payload.Length == 0) return null;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string message = Str(root, "message") ?? "";
            string title = Str(root, "title") ?? "";
            if (message.Length == 0 && title.Length == 0) return null;

            string? image = null, icon = null;
            int? duration = null;
            var actions = new List<HaNotificationAction>();
            if (Get(root, "data") is { ValueKind: JsonValueKind.Object } data)
            {
                image = Str(data, "image");
                icon = Str(data, "icon_url");
                if (Get(data, "duration") is { } d)
                {
                    if (d.ValueKind == JsonValueKind.Number && d.TryGetInt32(out int seconds)) duration = seconds;
                    else if (d.ValueKind == JsonValueKind.String && int.TryParse(d.GetString(), out seconds)) duration = seconds;
                }
                if (duration is <= 0) duration = null;
                if (Get(data, "actions") is { ValueKind: JsonValueKind.Array } list)
                {
                    foreach (var a in list.EnumerateArray())
                    {
                        if (a.ValueKind != JsonValueKind.Object) continue;
                        string action = Str(a, "action") ?? "";
                        if (action.Length == 0 || actions.Count >= MaxActions) continue; // HASS.Agent skipped these too
                        actions.Add(new HaNotificationAction(action, Str(a, "title") is { Length: > 0 } t ? t : action));
                    }
                }
            }
            return new HaNotification(title, message, NullIfEmpty(image), NullIfEmpty(icon), duration, actions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The reply on the actions topic: {"action": ..., "input": null}.</summary>
    public static string ActionReply(string action) =>
        JsonSerializer.Serialize(new Dictionary<string, string?> { ["action"] = action, ["input"] = null });

    /// <summary>Data of the Home Assistant event "hass_agent_notifications".</summary>
    public static string ActionEvent(string deviceName, string action) =>
        JsonSerializer.Serialize(new Dictionary<string, string> { ["device_name"] = deviceName, ["action"] = action });

    private static JsonElement? Get(JsonElement e, string name)
    {
        foreach (var p in e.EnumerateObject())
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p.Value;
        return null;
    }

    private static string? Str(JsonElement e, string name) =>
        Get(e, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
