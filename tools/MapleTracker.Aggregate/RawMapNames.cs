using System.Text.Json.Nodes;
using MapleTracker.Core.Parsing;

namespace MapleTracker.Aggregate;

/// <summary>
/// For dummy data: writes a share of the records' maps the way an older or other client might send them, and the aggregator
/// still takes (<see cref="GameIndex.CanonicalMap"/>): "Street: Name", a misread street ("Dunoeon: Ant Tunnel I"), l for I,
/// lower case. Only names the aggregator turns back into the same map; the app itself sends the bare name (CONTRACT section 1).
/// Deterministic for a seed.
/// </summary>
public static class RawMapNames
{
    public const double DefaultShare = 0.15;

    /// <summary>The contributions (ndjson lines) with about <paramref name="share"/> of their records' maps written raw.</summary>
    public static List<string> Apply(IReadOnlyList<string> contributions, GameIndex game, double share = DefaultShare, int seed = 1)
    {
        var rng = new Random(seed);
        var result = new List<string>(contributions.Count);
        foreach (var line in contributions)
        {
            if (share <= 0 || JsonNode.Parse(line) is not JsonObject upload)
            {
                result.Add(line);
                continue;
            }
            var changed = false;
            foreach (var list in new[] { upload["stretches"], upload["maps"] }.OfType<JsonArray>())
                foreach (var record in list.OfType<JsonObject>())
                {
                    if (record["map"]?.GetValue<string>() is not { } map || rng.NextDouble() >= share) continue;
                    if (Raw(map, game, rng) is not { } raw) continue;
                    record["map"] = raw;
                    changed = true;
                }
            result.Add(changed ? upload.ToJsonString(Json.Options) : line);
        }
        return result;
    }

    /// <summary>One raw spelling of a map, checked to come back as the same map; null when none does.</summary>
    public static string? Raw(string map, GameIndex game, Random rng)
    {
        if (game.MapsNamed(map).Select(m => m.StreetName).FirstOrDefault(s => s.Length > 0) is not { } street) return null;
        var raw = rng.Next(4) switch
        {
            0 => $"{street}: {map}",
            1 => $"{Misread(street)}: {map}",
            2 => $"{street}: {map.Replace('I', 'l')}",
            _ => $"{street}: {map.ToLowerInvariant()}",
        };
        return raw.Length <= 60 && game.CanonicalMap(raw) == map && MapNames.Same(raw[(raw.IndexOf(':') + 2)..], map) ? raw : null;
    }

    /// <summary>"Dungeon" read as "Dunoeon": the minimap font's g like an o.</summary>
    private static string Misread(string street) =>
        street.Contains('g', StringComparison.Ordinal) ? street.Replace('g', 'o') : street.Replace('a', 'o');
}
