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

    /// <summary>A cost per EXP point: "−0.12", "−3.1", "−45"; "0" when nothing was spent.</summary>
    public static string Cost(double value)
    {
        var abs = Math.Abs(value);
        if (abs < 0.005) return "0";
        return "−" + abs.ToString(abs < 1 ? "0.00" : abs < 10 ? "0.0#" : "#,0", Inv);
    }

    /// <summary>"≈ 1.24M" for an EXP number worked out from the bar's percentage rather than read (from about level 57).</summary>
    public static string Exp(double value, bool approximate) => (approximate ? "≈ " : "") + Compact(value);

    public static string Number(long value) => value.ToString("#,0", Inv);

    /// <summary>
    /// A number with decimals, always with a decimal point ("0.2", never "0,2"), like every other number the app shows:
    /// a decimal comma from the PC's language next to dots elsewhere reads as a different number.
    /// </summary>
    public static string Decimal(double value, string format = "0.#") => value.ToString(format, Inv);

    /// <summary>When something happened, by local calendar day: "today", "yesterday", "3 days ago".</summary>
    public static string Ago(DateTimeOffset at)
    {
        var days = (DateTime.Now.Date - at.ToLocalTime().Date).Days;
        return days switch { <= 0 => "today", 1 => "yesterday", _ => $"{days} days ago" };
    }

    /// <summary>An average with one decimal below 100 ("7.4"), else as <see cref="Compact"/>.</summary>
    public static string Average(double value) => Math.Abs(value) < 100 ? value.ToString("0.#", Inv) : Compact(value);

    /// <summary>"Victoria Road: The Forest East of Henesys" → "The Forest East of Henesys".</summary>
    public static string ShortMap(string map)
    {
        var split = map.LastIndexOf(": ", StringComparison.Ordinal);
        return split >= 0 ? map[(split + 2)..] : map;
    }

    /// <summary>Same notation as the game: "2.08%".</summary>
    public static string Percent(decimal value) => value.ToString("0.00", Inv) + "%";

    /// <summary>Stopwatch style: "4:05", "12:04", "1:02:03".</summary>
    public static string Clock(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";

    /// <summary>Time to next level with the clock time it will be: "42m 05s (~21:40)"; "–" when not known.</summary>
    public static string Eta(Core.Tracking.LevelEta? eta) =>
        eta is { Time: { } t, At: { } at } ? $"{Duration(t)} (~{at.ToLocalTime():HH:mm})" : "–";

    /// <summary>A time ahead with the clock time: "2h 10m (~21:40)"; "–" when not known.</summary>
    public static string Ahead(TimeSpan? t, DateTimeOffset now) =>
        t is { } d ? $"{Duration(d)} (~{(now + d).ToLocalTime():HH:mm})" : "–";

    /// <summary>Short, for compact lines: "42m", "1h05", "3d".</summary>
    public static string ShortDuration(TimeSpan? t)
    {
        if (t is not { } d) return "–";
        if (d.TotalDays >= 2) return $"{(int)d.TotalDays}d";
        if (d.TotalHours >= 1) return $"{(int)d.TotalHours}h{d.Minutes:00}";
        return $"{Math.Max(1, (int)Math.Ceiling(d.TotalMinutes))}m";
    }

    /// <summary>For a line of text: "1 h 12 min", "42 min", "under a minute", "3 days".</summary>
    public static string Spoken(TimeSpan t)
    {
        if (t.TotalDays >= 2) return $"{(int)t.TotalDays} days";
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours} h" + (t.Minutes > 0 ? $" {t.Minutes} min" : "");
        return t.TotalMinutes >= 1 ? $"{(int)Math.Ceiling(t.TotalMinutes)} min" : "under a minute";
    }

    /// <summary>0.642 → "64.2%", never rounded up to 100% before it is reached.</summary>
    public static string Fraction(double f) => (Math.Floor(f * 1000) / 10).ToString("0.#", Inv) + "%";

    /// <summary>
    /// The line windows show while the game isn't being read (the numbers then stop changing), or null while it is. When it is
    /// known what to do about it, that instead.
    /// </summary>
    public static string? NotReading(Vision.EngineStatus? status) => status?.Advice ?? status?.State switch
    {
        null or Vision.EngineState.Reading => null,
        Vision.EngineState.Paused => "MapleStory not in front: showing the last values",
        Vision.EngineState.NoGame => "MapleStory not found: showing the last values",
        _ => status!.Detail + ": showing the last values",
    };

    /// <summary>The game's display setting as seen, in the game's words where it has them; null while it isn't known.</summary>
    public static string? Display(Vision.EngineStatus? status) => status?.Display switch
    {
        Vision.Capture.UiDisplay.Native => "drawn at the window's size",
        Vision.Capture.UiDisplay.Stretched => "UI Size Default (stretched)",
        Vision.Capture.UiDisplay.Ideal1x => "UI Size Ideal (1×)",
        Vision.Capture.UiDisplay.Ideal2x => "UI Size Ideal (2×)",
        Vision.Capture.UiDisplay.Filtered => "display filter on",
        Vision.Capture.UiDisplay.Unknown => "not recognised, read as UI Size Default",
        _ => null,
    };

    public static string Duration(TimeSpan? t)
    {
        if (t is not { } d) return "–";
        if (d.TotalDays >= 2) return $"{(int)d.TotalDays}d";
        if (d.TotalHours >= 1) return $"{(int)d.TotalHours}h {d.Minutes:00}m";
        return $"{d.Minutes}m {d.Seconds:00}s";
    }
}
