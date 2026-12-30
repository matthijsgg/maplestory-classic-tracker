using System.Text.Json;
using MapleTracker.Core.GameData;
using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.Sharing.Totals;

/// <summary>One drop in everyone's totals: picked up per kill, most likely (95%) between <paramref name="Low"/> and <paramref name="High"/>.</summary>
public sealed record SharedDrop(string Item, double Rate, double Low, double High);

/// <summary>One monster in everyone's totals.</summary>
/// <param name="Players">How many players' kills it rests on; null in files made before the field was added.</param>
/// <param name="FullLoot">
/// False: from all solo play, not only play marked as picking up everything, so the rates are of what was picked up ("≈").
/// Null in files made before the field was added.
/// </param>
public sealed record SharedMonster(string Name, long Kills, int? Players, bool? FullLoot, IReadOnlyList<SharedDrop> Drops)
{
    public SharedDrop? Drop(string item) => Drops.FirstOrDefault(d => string.Equals(d.Item, item.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Everyone's drop rates (<c>drop-rates.json</c>, docs/shared-data/CONTRACT.md §4.8), as the app downloads them. Names are as
/// the tracker writes them; a kill can be "X or Y". Totals are of one game data build (<see cref="GameData"/>), and are only
/// used with that build's names (<see cref="DropVocabulary"/> checks).
/// </summary>
public sealed class SharedDropRates
{
    /// <summary>A monster's drops widen what uncertain readings may be read as only from this many kills of it, everyone's together.</summary>
    public const long MinKillsToExpect = 1000;

    private readonly Dictionary<string, SharedMonster> _byName;
    private readonly Dictionary<string, List<SharedMonster>> _byMobKey = new(StringComparer.Ordinal); // each name of "X or Y"

    private SharedDropRates(DateTimeOffset generatedAt, string gameData, IReadOnlyList<SharedMonster> monsters)
    {
        GeneratedAt = generatedAt;
        GameData = gameData;
        Monsters = monsters;
        _byName = monsters.GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var m in monsters)
            foreach (var part in PartyNaming.MobsIn(m.Name).Select(DropVocabulary.Key).Distinct())
            {
                if (!_byMobKey.TryGetValue(part, out var list)) _byMobKey[part] = list = [];
                list.Add(m);
            }
    }

    public DateTimeOffset GeneratedAt { get; }

    /// <summary>The game data build the totals were made in ("3.1").</summary>
    public string GameData { get; }

    public IReadOnlyList<SharedMonster> Monsters { get; }

    /// <summary>The monster by the name the tracker writes; null when everyone's totals don't have it.</summary>
    public SharedMonster? Get(string mob) => _byName.GetValueOrDefault(mob.Trim());

    /// <summary>
    /// Items others really get from these monsters, with strong evidence: <see cref="MinKillsToExpect"/> kills or more, and a
    /// range that doesn't reach 0. Mesos are no item. The names are as the file has them: the caller checks they exist.
    /// </summary>
    public IEnumerable<string> StrongDropsOf(IEnumerable<string> mobs) =>
        mobs.Select(DropVocabulary.Key).Distinct()
            .SelectMany(k => _byMobKey.GetValueOrDefault(k) ?? [])
            .Distinct()
            .Where(m => m.Kills >= MinKillsToExpect)
            .SelectMany(m => m.Drops)
            .Where(d => d.Low > 0 && d.Rate > 0 && d.Item != DropRates.Mesos)
            .Select(d => d.Item);

    /// <summary>The file, or null when it isn't one (not JSON, no build, no date, no monsters).</summary>
    public static SharedDropRates? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("gameData", out var build) || build.GetString() is not { Length: > 0 } gameData
                || !root.TryGetProperty("generatedAt", out var at) || !at.TryGetDateTimeOffset(out var generatedAt)
                || !root.TryGetProperty("monsters", out var monsters) || monsters.ValueKind != JsonValueKind.Object)
                return null;
            var list = new List<SharedMonster>();
            foreach (var m in monsters.EnumerateObject())
            {
                var v = m.Value;
                if (v.ValueKind != JsonValueKind.Object || m.Name.Trim().Length == 0) continue;
                var kills = v.TryGetProperty("kills", out var k) && k.TryGetInt64(out var kk) ? kk : 0;
                int? players = v.TryGetProperty("players", out var p) && p.TryGetInt32(out var pp) ? pp : null;
                bool? fullLoot = v.TryGetProperty("fullLoot", out var f) && f.ValueKind is JsonValueKind.True or JsonValueKind.False ? f.GetBoolean() : null;
                var drops = new List<SharedDrop>();
                if (v.TryGetProperty("drops", out var ds) && ds.ValueKind == JsonValueKind.Array)
                    foreach (var d in ds.EnumerateArray())
                    {
                        if (d.ValueKind != JsonValueKind.Array || d.GetArrayLength() < 4 || d[0].GetString() is not { Length: > 0 } item) continue;
                        if (!d[1].TryGetDouble(out var rate) || !d[2].TryGetDouble(out var low) || !d[3].TryGetDouble(out var high)) continue;
                        if (!(rate is > 0 and <= 1000) || low < 0 || high < low) continue;
                        drops.Add(new SharedDrop(item.Trim(), rate, low, high));
                    }
                list.Add(new SharedMonster(m.Name.Trim(), kills, players, fullLoot, drops.OrderByDescending(d => d.Rate).ToList()));
            }
            return new SharedDropRates(generatedAt, gameData, list);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}
