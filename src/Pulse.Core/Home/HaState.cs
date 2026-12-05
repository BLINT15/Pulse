using System.Globalization;
using System.Text.Json;

namespace Pulse.Core.Home;

/// <summary>An entity's state as Home Assistant reports it: the state text and its attributes.</summary>
public sealed record HaState(string EntityId, string State, IReadOnlyDictionary<string, JsonElement> Attributes, DateTimeOffset LastChanged)
{
    public static readonly IReadOnlyDictionary<string, JsonElement> NoAttributes = new Dictionary<string, JsonElement>();

    /// <summary>The part before the dot: light, switch, cover, …</summary>
    public string Domain => DomainOf(EntityId);

    /// <summary>The friendly name, or the entity id when it has none.</summary>
    public string Name => Text("friendly_name") is { Length: > 0 } n ? n : EntityId;

    /// <summary>unavailable or unknown: Home Assistant does not know the state now.</summary>
    public bool Unavailable => State is "unavailable" or "unknown" or "";

    public string? Text(string attribute) =>
        Attributes.TryGetValue(attribute, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => v.ToString(),
            _ => null,
        } : null;

    public double? Number(string attribute) =>
        Attributes.TryGetValue(attribute, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d) ? d
        : Attributes.TryGetValue(attribute, out v) && v.ValueKind == JsonValueKind.String &&
          double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d
        : null;

    /// <summary>The state as a number (sensors), or null.</summary>
    public double? StateNumber =>
        double.TryParse(State, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d) ? d : null;

    public static string DomainOf(string entityId)
    {
        int dot = entityId.IndexOf('.');
        return dot > 0 ? entityId[..dot] : "";
    }

    /// <summary>A plausible entity id: domain.object_id, lower case letters, digits and underscores.</summary>
    public static bool IsEntityId(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 255) return false;
        int dot = text.IndexOf('.');
        if (dot <= 0 || dot == text.Length - 1 || text.IndexOf('.', dot + 1) >= 0) return false;
        foreach (char c in text)
            if (!(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '.')) return false;
        return true;
    }
}

/// <summary>
/// The states Home Assistant streams after subscribe_entities, in its compressed form:
/// "a" adds whole states, "c" changes them ("+" new or changed values, "-" removed attributes),
/// "r" removes entities. Keys: "s" state, "a" attributes, "lc" last changed (Unix seconds).
/// </summary>
public static class HaCompressedStates
{
    /// <summary>Applies one event to <paramref name="states"/>; returns whether anything changed.</summary>
    public static bool Apply(IDictionary<string, HaState> states, JsonElement ev)
    {
        if (ev.ValueKind != JsonValueKind.Object) return false;
        bool changed = false;

        if (ev.TryGetProperty("a", out var added) && added.ValueKind == JsonValueKind.Object)
            foreach (var entity in added.EnumerateObject())
            {
                if (entity.Value.ValueKind != JsonValueKind.Object) continue;
                states[entity.Name] = new HaState(entity.Name, StateOf(entity.Value) ?? "",
                    AttributesOf(entity.Value) ?? HaState.NoAttributes, TimeOf(entity.Value) ?? DateTimeOffset.Now);
                changed = true;
            }

        if (ev.TryGetProperty("c", out var changes) && changes.ValueKind == JsonValueKind.Object)
            foreach (var entity in changes.EnumerateObject())
            {
                if (!states.TryGetValue(entity.Name, out var old) || entity.Value.ValueKind != JsonValueKind.Object) continue;
                var now = old;
                if (entity.Value.TryGetProperty("+", out var plus) && plus.ValueKind == JsonValueKind.Object)
                {
                    if (StateOf(plus) is { } s) now = now with { State = s };
                    if (TimeOf(plus) is { } t) now = now with { LastChanged = t };
                    if (AttributesOf(plus) is { Count: > 0 } a)
                    {
                        var merged = new Dictionary<string, JsonElement>(now.Attributes);
                        foreach (var (k, v) in a) merged[k] = v;
                        now = now with { Attributes = merged };
                    }
                }
                if (entity.Value.TryGetProperty("-", out var minus) && minus.ValueKind == JsonValueKind.Object &&
                    minus.TryGetProperty("a", out var gone) && gone.ValueKind == JsonValueKind.Array)
                {
                    var merged = new Dictionary<string, JsonElement>(now.Attributes);
                    foreach (var key in gone.EnumerateArray())
                        if (key.ValueKind == JsonValueKind.String) merged.Remove(key.GetString()!);
                    now = now with { Attributes = merged };
                }
                if (!ReferenceEquals(now, old))
                {
                    states[entity.Name] = now;
                    changed = true;
                }
            }

        if (ev.TryGetProperty("r", out var removed) && removed.ValueKind == JsonValueKind.Array)
            foreach (var id in removed.EnumerateArray())
                if (id.ValueKind == JsonValueKind.String && states.Remove(id.GetString()!)) changed = true;

        return changed;
    }

    /// <summary>A whole state object as get_states returns it (entity_id, state, attributes, last_changed).</summary>
    public static HaState? FromFull(JsonElement state)
    {
        if (state.ValueKind != JsonValueKind.Object || !state.TryGetProperty("entity_id", out var id) || id.ValueKind != JsonValueKind.String)
            return null;
        string s = state.TryGetProperty("state", out var st) && st.ValueKind == JsonValueKind.String ? st.GetString()! : "";
        var attributes = new Dictionary<string, JsonElement>();
        if (state.TryGetProperty("attributes", out var attrs) && attrs.ValueKind == JsonValueKind.Object)
            foreach (var p in attrs.EnumerateObject()) attributes[p.Name] = p.Value.Clone();
        var changed = state.TryGetProperty("last_changed", out var lc) && lc.ValueKind == JsonValueKind.String &&
                      DateTimeOffset.TryParse(lc.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : DateTimeOffset.Now;
        return new HaState(id.GetString()!, s, attributes, changed);
    }

    private static string? StateOf(JsonElement e) =>
        e.TryGetProperty("s", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;

    private static Dictionary<string, JsonElement>? AttributesOf(JsonElement e)
    {
        if (!e.TryGetProperty("a", out var a) || a.ValueKind != JsonValueKind.Object) return null;
        var result = new Dictionary<string, JsonElement>();
        foreach (var p in a.EnumerateObject()) result[p.Name] = p.Value.Clone();
        return result;
    }

    private static DateTimeOffset? TimeOf(JsonElement e) =>
        e.TryGetProperty("lc", out var lc) && lc.ValueKind == JsonValueKind.Number && lc.TryGetDouble(out double seconds)
            ? DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds * 1000)) : null;
}
