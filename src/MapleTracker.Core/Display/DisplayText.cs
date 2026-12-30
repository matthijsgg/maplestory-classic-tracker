using System.Globalization;

namespace MapleTracker.Core.Display;

/// <summary>
/// How the app writes numbers, times and map names, the same in its windows and in a shared picture. Always with a decimal
/// point, whatever the PC's language.
/// </summary>
public static class DisplayText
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

    /// <summary>"≈ 1.24M" for an EXP number worked out from the bar's percentage rather than read (from about level 57).</summary>
    public static string Exp(double value, bool approximate) => (approximate ? "≈ " : "") + Compact(value);

    public static string Number(long value) => value.ToString("#,0", Inv);

    /// <summary>A count small enough for an icon's corner, as the HUD's drops show it: 5, 240, 1.2K, 12K, 1.2M.</summary>
    public static string ItemCount(long n) => n switch
    {
        < 1_000 => n.ToString(Inv),
        < 10_000 => (n / 1_000.0).ToString("0.#", Inv) + "K",
        < 1_000_000 => (n / 1_000).ToString(Inv) + "K",
        _ => (n / 1_000_000.0).ToString("0.#", Inv) + "M",
    };

    /// <summary>"118%", "4.3%": a decimal only under 10.</summary>
    public static string Percent(double value) => value.ToString(Math.Abs(value) < 10 ? "0.#" : "0", Inv) + "%";

    /// <summary>"Victoria Road: The Forest East of Henesys" → "The Forest East of Henesys".</summary>
    public static string ShortMap(string map) => SplitMap(map).Name;

    /// <summary>A map's region, when its name has one, and its own name.</summary>
    public static (string? Region, string Name) SplitMap(string map)
    {
        var split = map.LastIndexOf(": ", StringComparison.Ordinal);
        return split >= 0 ? (map[..split], map[(split + 2)..]) : (null, map);
    }

    /// <summary>"3d", "1h 24m", "42m 05s"; "–" when not known.</summary>
    public static string Duration(TimeSpan? t)
    {
        if (t is not { } d) return "–";
        if (d.TotalDays >= 2) return $"{(int)d.TotalDays}d";
        if (d.TotalHours >= 1) return $"{(int)d.TotalHours}h {d.Minutes:00}m";
        return $"{d.Minutes}m {d.Seconds:00}s";
    }
}
