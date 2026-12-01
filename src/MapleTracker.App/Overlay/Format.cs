using System;
using System.Globalization;

namespace MapleTracker.App.Overlay;

internal static class Format
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>1234 → "1,234"; 1234567 → "1.23M".</summary>
    public static string Compact(double value)
    {
        var abs = Math.Abs(value);
        return abs switch
        {
            >= 1_000_000_000 => (value / 1_000_000_000).ToString("0.##", Inv) + "B",
            >= 1_000_000 => (value / 1_000_000).ToString("0.##", Inv) + "M",
            >= 100_000 => (value / 1_000).ToString("0.#", Inv) + "K",
            _ => value.ToString("#,0", Inv),
        };
    }

    public static string Number(long value) => value.ToString("#,0", Inv);

    /// <summary>Same notation as the game: "2.08%".</summary>
    public static string Percent(decimal value) => value.ToString("0.00", Inv) + "%";

    /// <summary>Stopwatch style: "4:05", "12:04", "1:02:03".</summary>
    public static string Clock(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";

    public static string Duration(TimeSpan? t)
    {
        if (t is not { } d) return "–";
        if (d.TotalDays >= 2) return $"{(int)d.TotalDays}d";
        if (d.TotalHours >= 1) return $"{(int)d.TotalHours}h {d.Minutes:00}m";
        return $"{d.Minutes}m {d.Seconds:00}s";
    }
}
