using Pulse.Core.Home;
using Pulse.Core.Input;

namespace Pulse.Core.Settings;

/// <summary>One entity on the home panel; the name, when set, replaces Home Assistant's.</summary>
public sealed record HomeTile
{
    public string EntityId { get; init; } = "";
    public string Name { get; init; } = "";
}

/// <summary>A system-wide hotkey that does something to an entity (toggle a light, raise a blind, …).</summary>
public sealed record HomeHotkey
{
    /// <summary>"Ctrl+Alt+NumPad1"; empty while the row is new.</summary>
    public string Hotkey { get; init; } = "";

    /// <summary>Empty while the row is new.</summary>
    public string EntityId { get; init; } = "";

    public HomeAction Action { get; init; } = HomeAction.Toggle;
}

/// <summary>
/// The home widget: the entities on its panel (in this order) and the hotkeys. The connection
/// (Home Assistant's address and token) is in <see cref="HomeAssistantSettings"/>.
/// </summary>
public sealed record HomeSettings
{
    public const int MaxTiles = 24;
    public const int MaxHotkeys = 30;
    public const int MaxNameLength = 40;

    public HomeTile[] Tiles { get; init; } = [];

    public HomeHotkey[] Hotkeys { get; init; } = [];

    /// <summary>A short on-screen note when a hotkey did something ("Nappali lámpa: Ég").</summary>
    public bool HotkeyIndicator { get; init; } = true;

    /// <summary>Entities the panel or a hotkey uses: the ones whose state is followed.</summary>
    public IReadOnlyCollection<string> Watched()
    {
        var ids = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var t in Tiles) if (HaState.IsEntityId(t.EntityId)) ids.Add(t.EntityId);
        foreach (var h in Hotkeys) if (HaState.IsEntityId(h.EntityId)) ids.Add(h.EntityId);
        return ids;
    }

    /// <summary>
    /// Tiles with a valid entity id, once each, at most <see cref="MaxTiles"/>, names trimmed;
    /// hotkeys with a valid (or empty) key and entity, at most <see cref="MaxHotkeys"/>. Arrays that
    /// are fine already are kept as they are (same instance), so unchanged settings compare equal.
    /// </summary>
    public HomeSettings Normalized()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var tiles = new List<HomeTile>();
        foreach (var t in Tiles ?? [])
        {
            if (t is null || tiles.Count >= MaxTiles) continue;
            string id = (t.EntityId ?? "").Trim().ToLowerInvariant();
            if (!HaState.IsEntityId(id) || !seen.Add(id)) continue;
            string name = (t.Name ?? "").Trim();
            if (name.Length > MaxNameLength) name = name[..MaxNameLength].TrimEnd();
            tiles.Add(t.EntityId == id && t.Name == name ? t : t with { EntityId = id, Name = name });
        }

        var hotkeys = new List<HomeHotkey>();
        foreach (var h in Hotkeys ?? [])
        {
            if (h is null || hotkeys.Count >= MaxHotkeys) continue;
            string id = (h.EntityId ?? "").Trim().ToLowerInvariant();
            if (id.Length > 0 && !HaState.IsEntityId(id)) id = "";
            string key = (h.Hotkey ?? "").Trim();
            if (key.Length > 0) key = Input.Hotkey.TryParse(key, out var parsed) ? parsed.Value.ToString() : "";
            var action = Enum.IsDefined(h.Action) ? h.Action : HomeAction.Toggle;
            hotkeys.Add(h.EntityId == id && h.Hotkey == key && h.Action == action ? h : h with { EntityId = id, Hotkey = key, Action = action });
        }

        return this with
        {
            Tiles = Same(Tiles, tiles) ? Tiles! : [.. tiles],
            Hotkeys = Same(Hotkeys, hotkeys) ? Hotkeys! : [.. hotkeys],
        };
    }

    private static bool Same<T>(T[]? before, List<T> after) where T : class =>
        before is not null && before.Length == after.Count && before.Zip(after).All(p => ReferenceEquals(p.First, p.Second));
}
