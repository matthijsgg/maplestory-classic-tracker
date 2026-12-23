using System.Text.Json;

namespace MapleTracker.Core.GameData;

/// <summary>
/// The drops this player has seen for certain, by map: an item name read cleanly (every letter recognised) or whose drawn
/// name fitted the line clearly better than any other (<see cref="Tracking.PickupLogLine.WeakName"/>). The drop table
/// (<see cref="DropTable"/>) comes from another version of the game and misses Classic World's own monsters and events;
/// what is learned here fills that in, so uncertain readings may later be read as these items too
/// (<see cref="DropVocabulary.Expected"/>).
/// <para>
/// One sighting could be a misreading that happened to spell a real name, so an item counts as known on a map from
/// <see cref="SightingsToKnow"/> sightings there. An item known on <see cref="MapsForEverywhere"/> maps or more drops
/// everywhere (an event's drops, potions).
/// </para>
/// Kept in learned-drops.json beside the settings, never sent anywhere. Safe to use from any thread.
/// </summary>
public sealed class LearnedDrops
{
    public const int SightingsToKnow = 2;
    public const int MapsForEverywhere = 3;

    public static string DefaultPath => Path.Combine(AppInfo.SettingsDirectory, "learned-drops.json");

    private readonly object _lock = new();

    // Map name (as the minimap reads, corrected) → item name → sure sightings.
    private readonly Dictionary<string, Dictionary<string, int>> _byMap = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string>? _everywhere;

    /// <summary>Raised (on the caller's thread) when an item becomes known on a map.</summary>
    public event Action? Changed;

    /// <summary>Changes since loaded: whether there is something to save.</summary>
    public bool Dirty { get; private set; }

    /// <summary>A sure sighting of <paramref name="item"/> on <paramref name="map"/>.</summary>
    public void Saw(string map, string item)
    {
        map = map.Trim();
        item = item.Trim();
        if (map.Length == 0 || item.Length == 0) return;
        bool becameKnown;
        lock (_lock)
        {
            if (!_byMap.TryGetValue(map, out var items)) _byMap[map] = items = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var seen = items.GetValueOrDefault(item) + 1;
            items[item] = seen;
            becameKnown = seen == SightingsToKnow;
            if (becameKnown) _everywhere = null;
            Dirty = true;
        }
        if (becameKnown) Changed?.Invoke();
    }

    /// <summary>Whether the item is known to drop on this map, or everywhere. With no map: on any map.</summary>
    public bool Known(string? map, string item)
    {
        item = item.Trim();
        lock (_lock)
        {
            if (Everywhere().Contains(item)) return true;
            if (map is null) return _byMap.Values.Any(items => items.GetValueOrDefault(item) >= SightingsToKnow);
            return _byMap.TryGetValue(map.Trim(), out var here) && here.GetValueOrDefault(item) >= SightingsToKnow;
        }
    }

    /// <summary>The items known to drop on this map, and those that drop everywhere. With no map: every item known anywhere.</summary>
    public IReadOnlyList<string> KnownOn(string? map)
    {
        lock (_lock)
        {
            IEnumerable<string> here = map is null
                ? _byMap.Values.SelectMany(KnownIn)
                : _byMap.TryGetValue(map.Trim(), out var items) ? KnownIn(items) : [];
            return here.Concat(Everywhere()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    /// <summary>How many sure sightings of the item on the map (tests, diagnostics).</summary>
    public int Sightings(string map, string item)
    {
        lock (_lock) return _byMap.TryGetValue(map.Trim(), out var items) ? items.GetValueOrDefault(item.Trim()) : 0;
    }

    private static IEnumerable<string> KnownIn(Dictionary<string, int> items) =>
        items.Where(kv => kv.Value >= SightingsToKnow).Select(kv => kv.Key);

    private HashSet<string> Everywhere() =>
        _everywhere ??= _byMap.Values.SelectMany(KnownIn)
            .GroupBy(i => i, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() >= MapsForEverywhere)
            .Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static LearnedDrops Load(string path)
    {
        var learned = new LearnedDrops();
        if (!File.Exists(path)) return learned;
        try
        {
            var data = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, int>>>(File.ReadAllText(path)) ?? [];
            foreach (var (map, items) in data)
                learned._byMap[map] = new Dictionary<string, int>(items.Where(kv => kv.Value > 0), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // Unreadable: start empty rather than crash; it is learned again.
        }
        return learned;
    }

    public void Save(string path)
    {
        string json;
        lock (_lock)
        {
            json = JsonSerializer.Serialize(
                _byMap.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(kv => kv.Key, kv => kv.Value.OrderBy(i => i.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(i => i.Key, i => i.Value)),
                new JsonSerializerOptions { WriteIndented = true });
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, path, overwrite: true);
        Dirty = false;
    }
}
