using Pulse.Core.Settings;

namespace Pulse.Core.Dates;

/// <summary>One event now: the date it counts to (local), and the time left (negative once passed).</summary>
public sealed record CountdownItem(CountdownDate Event, DateTime Target, TimeSpan Remaining)
{
    public bool Passed => Remaining <= TimeSpan.Zero;
}

/// <summary>
/// The dates' arithmetic: the next occurrence of a yearly event, the time left across daylight
/// saving changes (through UTC), the order of the list, the one on the taskbar, and the dates
/// reached in a time span (for the notification). Pure, so it can be tested with any clock and zone.
/// </summary>
public static class CountdownMath
{
    /// <summary>The date counted to: the event's own, or for a yearly one the first one after <paramref name="afterLocal"/>.</summary>
    public static DateTime Occurrence(CountdownDate e, DateTime afterLocal)
    {
        if (!e.Yearly) return e.Date;
        for (int year = Math.Max(afterLocal.Year, 1); year < 9999; year++)
        {
            var date = OnYear(e.Date, year);
            if (date > afterLocal) return date;
        }
        return e.Date;
    }

    /// <summary>The same day and time in another year; February 29 is February 28 outside leap years.</summary>
    public static DateTime OnYear(DateTime date, int year)
    {
        int day = Math.Min(date.Day, DateTime.DaysInMonth(year, date.Month));
        return new DateTime(year, date.Month, day, date.Hour, date.Minute, 0, DateTimeKind.Unspecified);
    }

    /// <summary>A local wall-clock time as UTC. A time skipped by the spring change counts from the moment after the jump.</summary>
    public static DateTime ToUtc(DateTime local, TimeZoneInfo zone)
    {
        var t = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        for (int i = 0; i < 8 && zone.IsInvalidTime(t); i++) t = t.AddMinutes(30);
        return TimeZoneInfo.ConvertTimeToUtc(t, zone);
    }

    /// <summary>Every event now: the upcoming ones first (nearest first), then the passed ones (latest first).</summary>
    public static IReadOnlyList<CountdownItem> Items(IEnumerable<CountdownDate> events, DateTime nowUtc, TimeZoneInfo zone)
    {
        var nowLocal = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone);
        return events
            .Select(e =>
            {
                var target = Occurrence(e, nowLocal);
                return new CountdownItem(e, target, ToUtc(target, zone) - nowUtc);
            })
            .OrderBy(i => i.Passed)
            .ThenBy(i => i.Passed ? -i.Remaining : i.Remaining)
            .ToList();
    }

    /// <summary>The taskbar's event: the chosen one, otherwise the nearest upcoming, otherwise the latest passed.</summary>
    public static CountdownItem? Shown(IReadOnlyList<CountdownItem> items, string? shownId) =>
        (shownId is null ? null : items.FirstOrDefault(i => i.Event.Id == shownId)) ?? items.FirstOrDefault();

    /// <summary>The events whose date came in (<paramref name="fromUtc"/>, <paramref name="toUtc"/>], with that date.</summary>
    public static IReadOnlyList<CountdownItem> Reached(IEnumerable<CountdownDate> events, DateTime fromUtc, DateTime toUtc, TimeZoneInfo zone)
    {
        var result = new List<CountdownItem>();
        if (toUtc <= fromUtc) return result;
        var fromLocal = TimeZoneInfo.ConvertTimeFromUtc(fromUtc, zone);
        foreach (var e in events)
        {
            var target = Occurrence(e, fromLocal);
            var utc = ToUtc(target, zone);
            if (utc > fromUtc && utc <= toUtc) result.Add(new CountdownItem(e, target, utc - toUtc));
        }
        return result;
    }
}
