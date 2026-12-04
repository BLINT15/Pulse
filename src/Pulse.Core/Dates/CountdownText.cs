using System.Globalization;
using Pulse.Core.Settings;

namespace Pulse.Core.Dates;

/// <summary>
/// How a countdown reads (Hungarian). Before the date the seconds are rounded up, so 0 shows only
/// when it is reached; after it the time gone by counts up the same way. Within a day every
/// format shows h:mm:ss.
/// </summary>
public static class CountdownText
{
    public const long Day = 86400;

    private static readonly CultureInfo Hungarian = CultureInfo.GetCultureInfo("hu-HU");

    /// <summary>The taskbar at full size and the panel: "27 nap 07:49:12", "27 nap 7 ó 49 p", "27 nap"; "07:49:12".</summary>
    public static string Long(TimeSpan remaining, CountdownFormat format)
    {
        long s = Seconds(remaining);
        if (s < Day) return Clock(s);
        long days = s / Day, h = s % Day / 3600, m = s % 3600 / 60;
        return format switch
        {
            CountdownFormat.Seconds => $"{days} nap {h:00}:{m:00}:{s % 60:00}",
            CountdownFormat.Minutes => $"{days} nap {h} ó {m} p",
            _ => $"{days} nap",
        };
    }

    /// <summary>The compact taskbar: "27n 07:49:12", "27n 7ó 49p", "27 nap"; "07:49:12".</summary>
    public static string Short(TimeSpan remaining, CountdownFormat format)
    {
        long s = Seconds(remaining);
        if (s < Day) return Clock(s);
        long days = s / Day, h = s % Day / 3600, m = s % 3600 / 60;
        return format switch
        {
            CountdownFormat.Seconds => $"{days}n {h:00}:{m:00}:{s % 60:00}",
            CountdownFormat.Minutes => $"{days}n {h}ó {m}p",
            _ => $"{days} nap",
        };
    }

    /// <summary>The icon-sized taskbar: the largest unit only, "27" and "nap", "7" and "óra", "49" and "perc", "12" and "mp".</summary>
    public static (string Value, string Unit) Icon(TimeSpan remaining)
    {
        long s = Seconds(remaining);
        if (s >= Day) return ((s / Day).ToString(CultureInfo.InvariantCulture), "nap");
        if (s >= 3600) return ((s / 3600).ToString(CultureInfo.InvariantCulture), "óra");
        if (s >= 60) return ((s / 60).ToString(CultureInfo.InvariantCulture), "perc");
        return (s.ToString(CultureInfo.InvariantCulture), "mp");
    }

    /// <summary>
    /// How long the text stays the same (at most a minute, so a changed system clock shows soon).
    /// The seconds format and the last day change every second, the others every minute or day.
    /// </summary>
    public static TimeSpan UntilChange(TimeSpan remaining, CountdownFormat format)
    {
        double r = remaining.TotalSeconds;
        double unit = Seconds(remaining) < Day ? 1 : format switch
        {
            CountdownFormat.Seconds => 1,
            CountdownFormat.Minutes => 60,
            _ => Day,
        };
        double due;
        if (r > 0)
        {
            // Shown: ceil(r), cut to whole units; it drops when r falls to (that many units) - 1 s.
            double shown = Math.Floor(Math.Ceiling(r - 1e-9) / unit) * unit;
            due = r - (shown - 1);
        }
        else
        {
            double gone = -r;
            due = (Math.Floor(gone / unit + 1e-9) + 1) * unit - gone;
        }
        return TimeSpan.FromSeconds(Math.Clamp(due, 0.001, 60));
    }

    /// <summary>The date in words: "2026. december 31., csütörtök 0:00".</summary>
    public static string Date(DateTime local) => local.ToString("yyyy. MMMM d., dddd H:mm", Hungarian);

    /// <summary>A date for a list: "2026. dec. 31. 0:00".</summary>
    public static string MediumDate(DateTime local) => local.ToString("yyyy. MMM d. H:mm", Hungarian);

    /// <summary>A short date: "dec. 31." (with the time when it is not midnight: "dec. 31. 18:00").</summary>
    public static string ShortDate(DateTime local) =>
        local.ToString(local.TimeOfDay == TimeSpan.Zero ? "MMM d." : "MMM d. H:mm", Hungarian);

    /// <summary>A time of day as typed: "18:30", "8.05", "18". Null when it is not one.</summary>
    public static TimeSpan? ParseTime(string? text)
    {
        string s = (text ?? "").Trim().Replace('.', ':');
        if (s.Length == 0) return TimeSpan.Zero;
        var parts = s.Split(':');
        if (parts.Length > 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int h)) return null;
        int m = 0;
        if (parts.Length == 2 && (parts[1].Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out m))) return null;
        return h is >= 0 and < 24 && m is >= 0 and < 60 ? new TimeSpan(h, m, 0) : null;
    }

    /// <summary>"0:00", "18:30".</summary>
    public static string Time(DateTime local) => local.ToString("H:mm", CultureInfo.InvariantCulture);

    /// <summary>The event's name, or its date when it has none.</summary>
    public static string Label(CountdownItem item) => item.Event.Name.Length > 0 ? item.Event.Name : ShortDate(item.Target);

    /// <summary>Whole seconds shown: left (rounded up) before the date, gone by (rounded down) after it.</summary>
    public static long Seconds(TimeSpan remaining)
    {
        double r = remaining.TotalSeconds;
        return r > 0 ? (long)Math.Ceiling(r - 1e-9) : (long)Math.Floor(-r + 1e-9);
    }

    /// <summary>"07:49:12", or "49:12" under an hour.</summary>
    private static string Clock(long s) => s >= 3600 ? $"{s / 3600:00}:{s % 3600 / 60:00}:{s % 60:00}" : $"{s / 60:00}:{s % 60:00}";
}
