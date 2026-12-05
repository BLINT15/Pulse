using System.Globalization;
using System.Text;

namespace Pulse.Core.Home;

/// <summary>What a click or a hotkey does to an entity.</summary>
public enum HomeAction { Toggle, TurnOn, TurnOff, Open, Close, Stop, Run }

/// <summary>A Home Assistant service call on one entity (call_service).</summary>
public sealed record HomeCall(string Domain, string Service, string EntityId, double? Temperature = null)
{
    public override string ToString() =>
        $"{Domain}.{Service} {EntityId}" + (Temperature is { } t ? $" {t.ToString(CultureInfo.InvariantCulture)}" : "");
}

/// <summary>An entity for the picker: id, name, area and its state when the list was read.</summary>
public sealed record HaEntityInfo(string EntityId, string Name, string Area, string State)
{
    public string Domain => HaState.DomainOf(EntityId);

    /// <summary>
    /// Every word of <paramref name="search"/> is somewhere in the name, area or id; case and
    /// accents do not count ("eloszoba" finds "Előszoba"). Culture rules would not do: in
    /// Hungarian "ő" is a letter of its own, not an "o" with an accent.
    /// </summary>
    public bool Matches(string search)
    {
        var words = Fold(search).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return true;
        string text = Fold($"{Name} {Area} {EntityId}");
        return words.All(w => text.Contains(w, StringComparison.Ordinal));
    }

    /// <summary>Lower case without accents: "Előszoba Lámpa" → "eloszoba lampa".</summary>
    public static string Fold(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }
}

/// <summary>
/// Which actions each kind of entity has, and the service calls behind them. Locks have none on
/// purpose: a misclick or a stray hotkey must not open a door.
/// </summary>
public static class HomeActions
{
    private static readonly HashSet<string> Switchable =
        ["light", "switch", "fan", "input_boolean", "media_player", "humidifier", "siren", "automation", "remote"];

    /// <summary>Domains the panel can switch on and off (they count as "on" on the taskbar).</summary>
    public static bool IsSwitchable(string domain) => Switchable.Contains(domain);

    public static IReadOnlyList<HomeAction> For(string domain) => domain switch
    {
        _ when IsSwitchable(domain) => [HomeAction.Toggle, HomeAction.TurnOn, HomeAction.TurnOff],
        "cover" => [HomeAction.Open, HomeAction.Close, HomeAction.Stop, HomeAction.Toggle],
        "scene" or "script" or "button" or "input_button" => [HomeAction.Run],
        _ => [],
    };

    /// <summary>What a click on the entity's tile does, or null (sensors, locks, climate: their own controls or none).</summary>
    public static HomeAction? Primary(string domain) => domain switch
    {
        _ when IsSwitchable(domain) => HomeAction.Toggle,
        "scene" or "script" or "button" or "input_button" => HomeAction.Run,
        _ => null,
    };

    /// <summary>The service call for an action, or null if the entity has no such action.</summary>
    public static HomeCall? Call(string entityId, HomeAction action)
    {
        string domain = HaState.DomainOf(entityId);
        if (!For(domain).Contains(action)) return null;
        string service = (domain, action) switch
        {
            ("cover", HomeAction.Open) => "open_cover",
            ("cover", HomeAction.Close) => "close_cover",
            ("cover", HomeAction.Stop) => "stop_cover",
            ("button" or "input_button", HomeAction.Run) => "press",
            (_, HomeAction.Run) => "turn_on", // scene, script
            (_, HomeAction.TurnOn) => "turn_on",
            (_, HomeAction.TurnOff) => "turn_off",
            _ => "toggle",
        };
        return new HomeCall(domain, service, entityId);
    }

    /// <summary>A thermostat's target one step up or down, within its limits; null without a target.</summary>
    public static HomeCall? StepTemperature(HaState climate, int direction)
    {
        if (climate.Domain != "climate" || climate.Number("temperature") is not { } target) return null;
        double step = climate.Number("target_temp_step") is { } s && s > 0 ? s : 0.5;
        double min = climate.Number("min_temp") ?? 5, max = climate.Number("max_temp") ?? 35;
        double next = Math.Clamp(Math.Round((target + Math.Sign(direction) * step) / step) * step, min, max);
        return next == target ? null : new HomeCall("climate", "set_temperature", climate.EntityId, next);
    }

    /// <summary>The action's name in the settings (Hungarian), worded for the entity's kind.</summary>
    public static string Label(HomeAction action, string domain) => (action, domain) switch
    {
        (HomeAction.Toggle, "cover") => "Fel / le (váltás)",
        (HomeAction.Toggle, _) => "Be / ki (váltás)",
        (HomeAction.TurnOn, _) => "Bekapcsolás",
        (HomeAction.TurnOff, _) => "Kikapcsolás",
        (HomeAction.Open, _) => "Fel (nyitás)",
        (HomeAction.Close, _) => "Le (zárás)",
        (HomeAction.Stop, _) => "Megállítás",
        (HomeAction.Run, "button" or "input_button") => "Megnyomás",
        (HomeAction.Run, "scene") => "Bekapcsolás",
        (HomeAction.Run, _) => "Futtatás",
        _ => action.ToString(),
    };
}
