using System.Globalization;

namespace Pulse.Core.Home;

/// <summary>Hungarian texts for entity states: "Ég · 80%", "Nyitva · 40%", "21,5 °C", …</summary>
public static class HomeText
{
    private static readonly CultureInfo Hu = CultureInfo.GetCultureInfo("hu-HU");

    /// <summary>The state in words, with the useful detail (brightness, position, temperature).</summary>
    public static string State(HaState? s)
    {
        if (s is null) return "Nem található";
        if (s.State == "unavailable") return "Nem elérhető";
        if (s.State is "unknown" or "") return "Ismeretlen";
        return s.Domain switch
        {
            "light" => s.State == "on"
                ? s.Number("brightness") is { } b ? $"Ég · {Math.Round(b / 255 * 100):0}%" : "Ég"
                : "Nem ég",
            "fan" => s.State == "on"
                ? s.Number("percentage") is { } p and > 0 ? $"Be · {p:0}%" : "Be"
                : "Ki",
            "switch" or "input_boolean" or "automation" or "siren" or "remote" or "humidifier" => OnOff(s.State),
            "media_player" => s.State switch
            {
                "off" => "Ki",
                "on" => "Be",
                "idle" => "Tétlen",
                "playing" => s.Text("media_title") is { Length: > 0 } title ? $"Lejátszás · {title}" : "Lejátszás",
                "paused" => "Szünetel",
                "standby" => "Készenlét",
                "buffering" => "Betöltés…",
                _ => s.State,
            },
            "cover" => s.State switch
            {
                "open" => s.Number("current_position") is { } pos and < 100 ? $"Nyitva · {pos:0}%" : "Nyitva",
                "closed" => "Zárva",
                "opening" => "Nyílik…",
                "closing" => "Záródik…",
                _ => s.State,
            },
            "climate" => Climate(s),
            "lock" => s.State switch
            {
                "locked" => "Zárva",
                "unlocked" => "Nyitva",
                "locking" => "Zárás…",
                "unlocking" => "Nyitás…",
                "jammed" => "Elakadt",
                "open" => "Nyitva",
                _ => s.State,
            },
            "binary_sensor" => Binary(s),
            "script" => s.State == "on" ? "Fut" : "",
            "scene" or "button" or "input_button" => "",
            "person" or "device_tracker" => s.State switch { "home" => "Otthon", "not_home" => "Távol", _ => s.State },
            "weather" => Weather(s),
            "sun" => s.State == "above_horizon" ? "Nappal" : "Éjszaka",
            _ => Value(s),
        };
    }

    /// <summary>Switched on (lights, switches, a TV that is not off): counted on the taskbar.</summary>
    public static bool IsOn(HaState? s) =>
        s is not null && !s.Unavailable && HomeActions.IsSwitchable(s.Domain) &&
        s.State is not ("off" or "standby");

    /// <summary>A sensor-like state: the number with its unit ("21,5 °C"), or the state as it is.</summary>
    public static string Value(HaState s)
    {
        string unit = s.Text("unit_of_measurement") ?? "";
        if (s.StateNumber is { } n) return unit.Length > 0 ? $"{Number(n)} {unit}" : Number(n);
        return unit.Length > 0 ? $"{s.State} {unit}" : s.State;
    }

    /// <summary>Hungarian number: one decimal at most (none from 100 up), decimal comma.</summary>
    public static string Number(double value)
    {
        double rounded = Math.Abs(value) >= 100 ? Math.Round(value, MidpointRounding.AwayFromZero) : Math.Round(value, 1, MidpointRounding.AwayFromZero);
        return rounded.ToString("0.#", Hu);
    }

    /// <summary>A thermostat without its target: the panel shows that between its − and + buttons.</summary>
    public static string ClimateNow(HaState s) => s.Unavailable || s.Domain != "climate" ? State(s) : Climate(s, withTarget: false);

    private static string OnOff(string state) => state switch { "on" => "Be", "off" => "Ki", _ => state };

    private static string Climate(HaState s, bool withTarget = true)
    {
        var parts = new List<string>(3);
        if (s.State == "off") parts.Add("Ki");
        if (s.Number("current_temperature") is { } current) parts.Add($"{Number(current)} °C");
        if (withTarget && s.State != "off" && s.Number("temperature") is { } target) parts.Add($"cél {Number(target)} °C");
        string? action = s.Text("hvac_action") switch
        {
            "heating" => "fűt",
            "cooling" => "hűt",
            "drying" => "szárít",
            "fan" => "ventilál",
            _ => null,
        };
        if (action is not null) parts.Add(action);
        return parts.Count > 0 ? string.Join(" · ", parts) : s.State;
    }

    private static string Binary(HaState s)
    {
        bool on = s.State == "on";
        return s.Text("device_class") switch
        {
            "door" or "window" or "garage_door" or "opening" => on ? "Nyitva" : "Zárva",
            "motion" or "occupancy" => on ? "Mozgás" : "Nincs mozgás",
            "presence" => on ? "Jelen" : "Nincs jelen",
            "moisture" => on ? "Nedves" : "Száraz",
            "smoke" => on ? "Füst!" : "Rendben",
            "problem" => on ? "Probléma" : "Rendben",
            "connectivity" => on ? "Csatlakozva" : "Nincs kapcsolat",
            "plug" or "power" => on ? "Be" : "Ki",
            _ => OnOff(s.State),
        };
    }

    private static string Weather(HaState s)
    {
        string condition = s.State switch
        {
            "clear-night" => "Tiszta",
            "cloudy" => "Felhős",
            "fog" => "Ködös",
            "hail" => "Jégeső",
            "lightning" => "Villámlás",
            "lightning-rainy" => "Zivatar",
            "partlycloudy" => "Részben felhős",
            "pouring" => "Felhőszakadás",
            "rainy" => "Esős",
            "snowy" => "Havas",
            "snowy-rainy" => "Havas eső",
            "sunny" => "Napos",
            "windy" or "windy-variant" => "Szeles",
            "exceptional" => "Rendkívüli",
            _ => s.State,
        };
        return s.Number("temperature") is { } t ? $"{condition} · {Number(t)} {s.Text("temperature_unit") ?? "°C"}" : condition;
    }
}
