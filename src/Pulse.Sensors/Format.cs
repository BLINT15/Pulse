using System.Globalization;

namespace Pulse.Sensors;

/// <summary>Human-readable formatting (Hungarian number style: decimal comma).</summary>
public static class Format
{
    public static CultureInfo Culture { get; set; } = CultureInfo.GetCultureInfo("hu-HU");

    private static readonly string[] ByteUnits = ["B", "KB", "MB", "GB", "TB"];

    /// <summary>1536 → "1,5 KB"; uses binary multiples like Task Manager.</summary>
    public static string Bytes(double bytes, int decimals = 1)
    {
        if (double.IsNaN(bytes) || bytes < 0) return "–";
        int unit = 0;
        while (bytes >= 1024 && unit < ByteUnits.Length - 1)
        {
            bytes /= 1024;
            unit++;
        }
        int places = unit == 0 ? 0 : (bytes >= 100 ? 0 : decimals);
        return bytes.ToString("F" + places, Culture) + " " + ByteUnits[unit];
    }

    /// <summary>Network/disk rate, e.g. "12,3 MB/s". Values under 1 KB/s show as "0 KB/s".</summary>
    public static string Rate(double bytesPerSecond)
    {
        if (double.IsNaN(bytesPerSecond) || bytesPerSecond < 1024) return "0 KB/s";
        return Bytes(bytesPerSecond) + "/s";
    }

    /// <summary>Compact rate for the taskbar: "1,2M", "340K", "0K".</summary>
    public static string RateShort(double bytesPerSecond)
    {
        if (double.IsNaN(bytesPerSecond) || bytesPerSecond < 1024) return "0K";
        double kb = bytesPerSecond / 1024;
        if (kb < 1000) return kb.ToString(kb < 10 ? "F1" : "F0", Culture) + "K";
        double mb = kb / 1024;
        if (mb < 1000) return mb.ToString(mb < 10 ? "F1" : "F0", Culture) + "M";
        return (mb / 1024).ToString("F1", Culture) + "G";
    }

    public static string Percent(double? value) =>
        value is { } v && !double.IsNaN(v) ? Math.Clamp(Math.Round(v), 0, 100).ToString("F0", Culture) + "%" : "–";

    public static string Uptime(TimeSpan t)
    {
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays} nap {t.Hours} óra";
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours} óra {t.Minutes} perc";
        return $"{t.Minutes} perc";
    }

    public static string Number(double value, int decimals = 0) => value.ToString("F" + decimals, Culture);
}
