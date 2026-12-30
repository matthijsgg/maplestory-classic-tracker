using System.Text.Json;
using MapleTracker.Core.Characters;
using MapleTracker.Core.Display;
using MapleTracker.Core.Parsing;

namespace MapleTracker.Core.Sharing.Totals;

/// <summary>A median across players and the 25th–75th percentile around it.</summary>
public sealed record SharedRange(double Median, double Low, double High);

/// <summary>One cell of the training table: a map, a level band, a job (or group, or "all") and solo or party.</summary>
public sealed record SharedTrainingRow(
    string Map,
    int LevelBand,
    string Job,
    string Party,
    int Players,
    int Days,
    double Hours,
    SharedRange? ExpPerHour,
    bool ExpApproximate);

/// <summary>"You vs everyone" on one map: everyone's row for the level band and class it was found for.</summary>
/// <param name="Job">The row's job: a job key, a group key, or "all".</param>
/// <param name="Who">The row's class in words: "Fighter", "Warriors" or "all classes".</param>
public sealed record SharedComparison(string MapName, int LevelBand, string Job, string Who, SharedTrainingRow Row)
{
    public SharedRange Exp => Row.ExpPerHour!;

    /// <summary>"Everyone at level 35–39 as Fighter: 152K EXP/h (typical), you: 140K". Without your own EXP/h, only everyone's.</summary>
    public string Line(double? own, bool ownApproximate = false) =>
        $"Everyone at level {SharedTraining.BandText(LevelBand)} {(Job == SharedTraining.All ? "(all classes)" : "as " + Who)}: " +
        $"{DisplayText.Exp(Exp.Median, Row.ExpApproximate)} EXP/h (typical)" +
        (own is > 0 ? $", you: {DisplayText.Exp(own.Value, ownApproximate)}" : "");

    /// <summary>The middle half's range and what it rests on, for the line's tooltip.</summary>
    public string Details =>
        $"Half of the players get between {DisplayText.Compact(Exp.Low)} and {DisplayText.Compact(Exp.High)} EXP/h here, solo " +
        $"({Row.Players} players, {Row.Hours.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} h)." +
        (Row.ExpApproximate ? " ≈ most of it worked out from the bar's percentage." : "");
}

/// <summary>
/// Everyone's training table (<c>training.json</c>, docs/shared-data/CONTRACT.md §4.2), as the app downloads it. Only cells that
/// pass the publishing threshold (3+ players on 2+ days) are in the file, so a row found here may be shown.
/// </summary>
public sealed class SharedTraining
{
    public const string All = "all";
    public const string Solo = "solo";

    private readonly Dictionary<string, string> _keyOfName = new(MapNames.Comparer); // map name → its key in the file
    private readonly Dictionary<string, string> _nameOfKey = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Map, int Band, string Job, string Party), SharedTrainingRow> _rows = new();

    private SharedTraining(DateTimeOffset generatedAt, string gameData)
    {
        GeneratedAt = generatedAt;
        GameData = gameData;
    }

    public DateTimeOffset GeneratedAt { get; }
    public string GameData { get; }
    public int Count => _rows.Count;

    /// <summary>The contract's level band: 35 for levels 35–39.</summary>
    public static int BandOf(int level) => level / 5 * 5;

    /// <summary>"35–39"; "1–4" for band 0.</summary>
    public static string BandText(int band) => $"{Math.Max(1, band)}–{band + 4}";

    /// <summary>
    /// Everyone's EXP/h on <paramref name="map"/> (the name as the minimap reads it, or the game's spelling) at the level band of
    /// <paramref name="level"/>, solo: for the job (<see cref="JobNames"/> key) when there is a row for it, else its group
    /// ("warriors"), else all classes. Null when the map, the band or a row with an EXP/h isn't in the file: then nothing is shown.
    /// </summary>
    public SharedComparison? Compare(string? map, int? level, string? job)
    {
        if (map is null || level is not { } lv || lv < 1 || KeyOf(map) is not { } key) return null;
        var band = BandOf(lv);
        var known = JobNames.Get(job);
        var tries = new List<(string Job, string Who)>();
        if (known is not null) tries.Add((known.Key, known.Name));
        if (known?.Group is { } group) tries.Add((group, JobNames.Groups.FirstOrDefault(g => g.Key == group).Name ?? group));
        tries.Add((All, "all classes"));
        foreach (var (j, who) in tries)
            if (_rows.TryGetValue((key, band, j, Solo), out var row) && row.ExpPerHour is not null)
                return new SharedComparison(_nameOfKey[key], band, j, who, row);
        return null;
    }

    /// <summary>
    /// The map's key in the file: by its whole name, else by the name without the region the minimap writes before it
    /// ("Victoria Road: Forest Up North IX"; the totals name maps without it).
    /// </summary>
    private string? KeyOf(string map)
    {
        map = map.Trim();
        if (_keyOfName.TryGetValue(map, out var key)) return key;
        var colon = map.IndexOf(": ", StringComparison.Ordinal);
        return colon > 0 && _keyOfName.TryGetValue(map[(colon + 2)..].Trim(), out key) ? key : null;
    }

    /// <summary>The file, or null when it isn't one (not JSON, no build, no date, no rows).</summary>
    public static SharedTraining? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("gameData", out var build) || build.GetString() is not { Length: > 0 } gameData
                || !root.TryGetProperty("generatedAt", out var at) || !at.TryGetDateTimeOffset(out var generatedAt)
                || !root.TryGetProperty("maps", out var maps) || maps.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array)
                return null;
            var t = new SharedTraining(generatedAt, gameData);
            foreach (var m in maps.EnumerateObject())
            {
                if (m.Value.ValueKind != JsonValueKind.Object || !m.Value.TryGetProperty("name", out var n) || n.GetString() is not { Length: > 0 } name)
                    continue;
                t._nameOfKey[m.Name] = name.Trim();
                t._keyOfName.TryAdd(name.Trim(), m.Name);
            }
            foreach (var r in rows.EnumerateArray())
            {
                if (r.ValueKind != JsonValueKind.Object) continue;
                var map = Text(r, "map");
                var job = Text(r, "job");
                var party = Text(r, "party");
                if (map is null || job is null || party is null || !t._nameOfKey.ContainsKey(map)) continue;
                if (!r.TryGetProperty("levelBand", out var b) || !b.TryGetInt32(out var band)) continue;
                var row = new SharedTrainingRow(map, band, job, party,
                    Int(r, "players"), Int(r, "days"), r.TryGetProperty("hours", out var h) && h.TryGetDouble(out var hours) ? hours : 0,
                    Range(r, "expPerHour"),
                    r.TryGetProperty("expApproximate", out var a) && a.ValueKind == JsonValueKind.True);
                t._rows.TryAdd((map, band, job, party), row);
            }
            return t;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    private static int Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : 0;

    private static SharedRange? Range(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Object) return null;
        if (!v.TryGetProperty("median", out var m) || !m.TryGetDouble(out var median) || median <= 0) return null;
        var low = v.TryGetProperty("low", out var l) && l.TryGetDouble(out var lo) ? lo : median;
        var high = v.TryGetProperty("high", out var h) && h.TryGetDouble(out var hi) ? hi : median;
        return new SharedRange(median, low, high);
    }
}
