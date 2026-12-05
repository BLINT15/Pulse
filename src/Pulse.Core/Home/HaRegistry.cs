using System.Text.Json;

namespace Pulse.Core.Home;

/// <summary>
/// The entity list for the picker: every state (get_states) with its area, from the entity and
/// device registries. Hidden entities and configuration / diagnostic ones are left out. The
/// registries are best effort: without them the list still has every entity, without areas.
/// </summary>
public static class HaRegistry
{
    public static async Task<IReadOnlyList<HaEntityInfo>> ListAsync(HaApiClient client, CancellationToken ct)
    {
        var states = await client.CommandAsync("get_states", ct: ct).ConfigureAwait(false);
        JsonElement? areas = await TryAsync(client, "config/area_registry/list", ct).ConfigureAwait(false);
        JsonElement? devices = await TryAsync(client, "config/device_registry/list", ct).ConfigureAwait(false);
        JsonElement? entities = await TryAsync(client, "config/entity_registry/list_for_display", ct).ConfigureAwait(false)
                                ?? await TryAsync(client, "config/entity_registry/list", ct).ConfigureAwait(false);
        return Build(states, areas, devices, entities);
    }

    /// <summary>The list from the four answers (pure, for the tests). Sorted by area, then name.</summary>
    public static IReadOnlyList<HaEntityInfo> Build(JsonElement states, JsonElement? areas, JsonElement? devices, JsonElement? entities)
    {
        var areaNames = new Dictionary<string, string>(StringComparer.Ordinal);
        if (areas is { ValueKind: JsonValueKind.Array } a)
            foreach (var area in a.EnumerateArray())
                if (Str(area, "area_id") is { } id) areaNames[id] = Str(area, "name") ?? id;

        var deviceAreas = new Dictionary<string, string>(StringComparer.Ordinal);
        if (devices is { ValueKind: JsonValueKind.Array } d)
            foreach (var device in d.EnumerateArray())
                if (Str(device, "id") is { } id && Str(device, "area_id") is { } area) deviceAreas[id] = area;

        // list_for_display: {"entities":[{"ei","ai","di","hb","ec"}]}; list: [{"entity_id","area_id","device_id","hidden_by","entity_category"}]
        var entityAreas = new Dictionary<string, string>(StringComparer.Ordinal);
        var skip = new HashSet<string>(StringComparer.Ordinal);
        IEnumerable<JsonElement> registry = entities switch
        {
            { ValueKind: JsonValueKind.Object } o when o.TryGetProperty("entities", out var list) && list.ValueKind == JsonValueKind.Array => list.EnumerateArray(),
            { ValueKind: JsonValueKind.Array } list => list.EnumerateArray(),
            _ => [],
        };
        foreach (var e in registry)
        {
            if ((Str(e, "ei") ?? Str(e, "entity_id")) is not { } id) continue;
            bool hidden = Has(e, "hb") || Str(e, "hidden_by") is not null || Str(e, "disabled_by") is not null;
            bool category = Has(e, "ec") || Str(e, "entity_category") is not null;
            if (hidden || category) skip.Add(id);
            string? area = Str(e, "ai") ?? Str(e, "area_id");
            if (area is null && (Str(e, "di") ?? Str(e, "device_id")) is { } device) deviceAreas.TryGetValue(device, out area);
            if (area is not null) entityAreas[id] = areaNames.TryGetValue(area, out var name) ? name : area;
        }

        var result = new List<HaEntityInfo>();
        if (states.ValueKind == JsonValueKind.Array)
            foreach (var s in states.EnumerateArray())
            {
                if (HaCompressedStates.FromFull(s) is not { } state || skip.Contains(state.EntityId)) continue;
                result.Add(new HaEntityInfo(state.EntityId, state.Name, entityAreas.GetValueOrDefault(state.EntityId, ""), state.State));
            }
        return result
            .OrderBy(e => e.Area.Length == 0)
            .ThenBy(e => e.Area, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static async Task<JsonElement?> TryAsync(HaApiClient client, string type, CancellationToken ct)
    {
        try { return await client.CommandAsync(type, ct: ct).ConfigureAwait(false); }
        catch (HaApiException ex)
        {
            Log.Info($"Home: {type} not available ({ex.Message})");
            return null;
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    /// <summary>A display entry's flag or category: present and not null/false.</summary>
    private static bool Has(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is not (JsonValueKind.Null or JsonValueKind.False);
}
