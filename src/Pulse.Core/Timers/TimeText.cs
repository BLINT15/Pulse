namespace Pulse.Core.Timers;

/// <summary>How the stopwatch, the timer and their lengths read (Hungarian units).</summary>
public static class TimeText
{
    /// <summary>A stopwatch: whole seconds gone by, "00:12", "1:02:03".</summary>
    public static string Elapsed(TimeSpan t) => Clock(Math.Max(0, (long)Math.Floor(t.TotalSeconds + 1e-9)));

    /// <summary>A stopwatch with tenths: "00:12.3", "1:02:03.4".</summary>
    public static string ElapsedTenths(TimeSpan t)
    {
        long tenths = Math.Max(0, (long)Math.Floor(t.TotalSeconds * 10 + 1e-6));
        return $"{Clock(tenths / 10)}.{tenths % 10}";
    }

    /// <summary>A countdown: whole seconds left, rounded up (24:59 right after the start of 25:00).</summary>
    public static string Remaining(TimeSpan t) => Clock(SecondsLeft(t));

    public static long SecondsLeft(TimeSpan t) => Math.Max(0, (long)Math.Ceiling(t.TotalSeconds - 1e-9));

    /// <summary>"05:00", or "1:05:00" from an hour.</summary>
    public static string Clock(long seconds) =>
        seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60:00}:{seconds % 60:00}";

    /// <summary>A length in words: "5 perc", "7 perc 30 mp", "1 óra 30 perc", "45 mp".</summary>
    public static string Length(TimeSpan t)
    {
        long s = (long)Math.Round(t.TotalSeconds);
        long h = s / 3600, m = s / 60 % 60, sec = s % 60;
        var parts = new List<string>(3);
        if (h > 0) parts.Add($"{h} óra");
        if (m > 0) parts.Add($"{m} perc");
        if (sec > 0 || parts.Count == 0) parts.Add($"{sec} mp");
        return string.Join(' ', parts);
    }

    /// <summary>
    /// A length as typed: "5" (minutes), "7:30" (minutes and seconds), "1:00:00", or with units
    /// "90s", "2m", "1h 30m", "1 óra 5 perc". Null when it is not a length between 1 s and 24 h.
    /// </summary>
    public static TimeSpan? ParseLength(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string s = text.Trim().ToLowerInvariant().Replace(',', '.');
        TimeSpan? result = s.Contains(':') ? ParseClock(s) : ParseUnits(s);
        return result is { } r && r >= TimeSpan.FromSeconds(1) && r <= MaxTyped ? r : null;
    }

    private static readonly TimeSpan MaxTyped = TimeSpan.FromHours(24) - TimeSpan.FromSeconds(1);

    private static TimeSpan? ParseClock(string s)
    {
        var parts = s.Split(':');
        if (parts.Length is < 2 or > 3) return null;
        var numbers = new long[parts.Length];
        for (int i = 0; i < parts.Length; i++)
            if (!long.TryParse(parts[i].Trim(), out numbers[i]) || numbers[i] < 0 || numbers[i] > 100000) return null;
        // Every part after the first is 0-59: "7:30", "1:05:00".
        for (int i = 1; i < numbers.Length; i++)
            if (numbers[i] > 59) return null;
        return parts.Length == 2
            ? TimeSpan.FromSeconds(numbers[0] * 60 + numbers[1])
            : TimeSpan.FromSeconds(numbers[0] * 3600 + numbers[1] * 60 + numbers[2]);
    }

    /// <summary>"5", "2.5", "90s", "2m", "1h 30m", "1 óra 5 perc 10 mp"; a bare number is minutes.</summary>
    private static TimeSpan? ParseUnits(string s)
    {
        double total = 0;
        int i = 0;
        bool any = false;
        while (i < s.Length)
        {
            while (i < s.Length && s[i] == ' ') i++;
            if (i >= s.Length) break;
            int start = i;
            while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.')) i++;
            if (i == start || !double.TryParse(s[start..i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double value)) return null;
            while (i < s.Length && s[i] == ' ') i++;
            int unitStart = i;
            while (i < s.Length && char.IsLetter(s[i])) i++;
            double factor = s[unitStart..i] switch
            {
                "" or "m" or "p" or "perc" or "min" => 60,
                "s" or "mp" or "sec" or "másodperc" => 1,
                "h" or "ó" or "óra" or "o" or "ora" => 3600,
                _ => double.NaN,
            };
            if (double.IsNaN(factor)) return null;
            total += value * factor;
            any = true;
        }
        return any && total < TimeSpan.MaxValue.TotalSeconds / 2 ? TimeSpan.FromSeconds(Math.Round(total)) : null;
    }
}
