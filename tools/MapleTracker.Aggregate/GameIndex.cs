using System.Text.Json;
using MapleTracker.Core.GameData;
using MapleTracker.Core.Network;
using MapleTracker.Core.Tracking;

namespace MapleTracker.Aggregate;

/// <summary>
/// One maplestory.io build's game data for this tool, read through Core's <see cref="GameDataClient"/> and its cache
/// (%LOCALAPPDATA%\maplestory-classic-tracker\cache\maplestory-io\MCW\{version}\). Details missing from the cache are
/// fetched only when allowed, paced by the client, and at most <see cref="MaxRequests"/> of them.
/// </summary>
public sealed class GameIndex
{
    private readonly GameDataClient _client;
    private readonly Dictionary<string, object?> _details = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<GameMobInfo>> _mobsByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, GameItem> _itemByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<GameMapInfo>> _mapsByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly GameMapNames _mapNames;
    private readonly HashSet<int> _bosses = [];
    private readonly Dictionary<int, int> _requiredLevel = new();
    private int _fetched;

    private GameIndex(GameDataClient client, string version, IReadOnlyList<GameMobInfo> mobs, IReadOnlyList<GameItem> items,
        IReadOnlyList<GameMapInfo> maps, bool fetch, int maxRequests)
    {
        _client = client;
        Version = version;
        Mobs = mobs;
        Items = items;
        Maps = maps;
        Fetch = fetch;
        MaxRequests = maxRequests;
        foreach (var m in mobs)
        {
            if (!_mobsByName.TryGetValue(m.Name, out var list)) _mobsByName[m.Name] = list = [];
            list.Add(m);
        }
        // Names repeat (a cash copy, an event copy): the one that can drop, then the lowest id.
        foreach (var i in items.OrderByDescending(i => i.CanDrop).ThenBy(i => i.Id)) _itemByName.TryAdd(i.Name, i);
        foreach (var m in maps)
        {
            if (!_mapsByName.TryGetValue(m.Name, out var list)) _mapsByName[m.Name] = list = [];
            list.Add(m);
        }
        _mapNames = new GameMapNames(version, maps);
        Vocabulary = new DropVocabulary(mobs.Select(m => m.Name), items, new DropTable(new Dictionary<string, IReadOnlyList<string>>()));
    }

    public string Version { get; }
    public IReadOnlyList<GameMobInfo> Mobs { get; }
    public IReadOnlyList<GameItem> Items { get; }
    public IReadOnlyList<GameMapInfo> Maps { get; }
    public DropVocabulary Vocabulary { get; }
    public bool Fetch { get; }
    public int MaxRequests { get; }

    /// <summary>Requests this index let through to maplestory.io.</summary>
    public int Fetched => _fetched;

    /// <summary>The client, for icons.</summary>
    public GameDataClient Client => _client;

    /// <summary>The newest build in the cache folder that has the three lists; null when none.</summary>
    public static string? NewestCached(string cacheRoot)
    {
        var region = Path.Combine(cacheRoot, GameDataVersion.Region);
        if (!Directory.Exists(region)) return null;
        return Directory.EnumerateDirectories(region).Select(Path.GetFileName).OfType<string>()
            .Where(v => GameDataVersion.IsRelease(v) && new[] { "mob", "item", "map" }.All(f => File.Exists(Path.Combine(region, v, f + ".json"))))
            .MaxBy(v => new Version(v.Contains('.') ? v : v + ".0"));
    }

    /// <param name="fetch">May ask maplestory.io for what isn't cached (the lists, details, icons).</param>
    public static async Task<GameIndex?> LoadAsync(string cacheRoot, string version, bool fetch, int maxRequests,
        GatedHttpClient http, TextWriter? log = null)
    {
        var client = new GameDataClient(new GameDataSettings { Enabled = fetch, Version = version }, http, cacheRoot);
        var mobJson = await client.GetAsync(version, "mob");
        var itemJson = await client.GetAsync(version, "item");
        var mapJson = await client.GetAsync(version, "map");
        if (mobJson is null || itemJson is null || mapJson is null)
        {
            log?.WriteLine($"Game data {version}: the lists aren't in {cacheRoot} and can't be fetched.");
            return null;
        }
        var index = new GameIndex(client, version, GameDataJson.Mobs(mobJson), GameDataJson.Items(itemJson), GameDataJson.Maps(mapJson),
            fetch, maxRequests);
        index.ReadExtras(mobJson, itemJson);
        return index;
    }

    // What Core's parsing leaves out: which monsters are bosses, and an equip's required level.
    private void ReadExtras(string mobJson, string itemJson)
    {
        try
        {
            using var mobs = JsonDocument.Parse(mobJson);
            foreach (var m in mobs.RootElement.EnumerateArray())
                if (m.TryGetProperty("isBoss", out var b) && b.ValueKind == JsonValueKind.True && m.TryGetProperty("id", out var id))
                    _bosses.Add(id.GetInt32());
            using var items = JsonDocument.Parse(itemJson);
            foreach (var i in items.RootElement.EnumerateArray())
                if (i.TryGetProperty("requiredLevel", out var r) && r.ValueKind == JsonValueKind.Number && i.TryGetProperty("id", out var id))
                    _requiredLevel[id.GetInt32()] = r.GetInt32();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
        }
    }

    public bool IsBoss(int mobId) => _bosses.Contains(mobId);

    public int? RequiredLevel(int itemId) => _requiredLevel.TryGetValue(itemId, out var r) ? r : null;

    // ── Names ────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Whether every monster in a kill's name ("X" or "X or Y") is in this build.</summary>
    public bool IsMob(string name) => GameIndex.MobsIn(name).All(n => _mobsByName.ContainsKey(n.Trim()));

    public IReadOnlyList<GameMobInfo> MobsNamed(string name) => _mobsByName.GetValueOrDefault(name.Trim()) ?? [];

    public GameItem? Item(string name) => _itemByName.GetValueOrDefault(name.Trim());

    public bool IsMap(string name) => _mapsByName.ContainsKey(name.Trim());

    /// <summary>
    /// The build's name for an upload's map (CONTRACT section 1): the name itself, or "Street: Name" and names equal but for
    /// spaces, case and l/I/1, as older or other clients may send them (<see cref="GameMapNames.Exact"/>). No OCR guessing: that
    /// is the app's (<see cref="GameMapNames.Canonical"/>). Null when not a map of this build: counted as unknown.
    /// </summary>
    public string? CanonicalMap(string name) =>
        _mapsByName.TryGetValue(name.Trim(), out var maps) ? maps[0].Name : _mapNames.Exact(name);

    public IReadOnlyList<GameMapInfo> MapsNamed(string name) => _mapsByName.GetValueOrDefault(name.Trim()) ?? [];

    // ── Details ──────────────────────────────────────────────────────────────────────────────────────────────

    public GameMob? MobDetail(int id) => Detail($"mob/{id}", GameDataJson.Mob);

    public GameMap? MapDetail(int id) => Detail($"map/{id}", GameDataJson.Map);

    public GameItemDetail? ItemDetail(int id, bool fetch = true) => Detail($"item/{id}", GameDataJson.Item, fetch);

    /// <summary>How many spawn points each monster has on the map (the detail lists every point).</summary>
    public IReadOnlyDictionary<int, int>? MapSpawns(int id) => Detail($"map/{id}", json =>
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("mobs", out var mobs) || mobs.ValueKind != JsonValueKind.Array)
                return new Dictionary<int, int>();
            return mobs.EnumerateArray().Where(m => m.TryGetProperty("id", out _)).GroupBy(m => m.GetProperty("id").GetInt32())
                .ToDictionary(g => g.Key, g => g.Count());
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }, cacheKey: $"spawns/{id}");

    /// <summary>Whether the detail is on disk already (no request needed).</summary>
    public bool IsCached(string path) => _client.Cached(Version, path) is not null;

    private T? Detail<T>(string path, Func<string, T?> parse, bool fetch = true, string? cacheKey = null) where T : class
    {
        cacheKey ??= path;
        if (_details.TryGetValue(cacheKey, out var known)) return known as T;
        var json = _client.Cached(Version, path);
        if (json is null && fetch && Fetch && _fetched < MaxRequests)
        {
            _fetched++;
            json = _client.GetAsync(Version, path).GetAwaiter().GetResult();
        }
        var value = json is null ? null : parse(json);
        _details[cacheKey] = value;
        return value;
    }

    /// <summary>A monster's level, HP and EXP: of the id spawning on <paramref name="mapIds"/> when there is one, else the lowest id.</summary>
    public GameMob? MobFor(string name, IEnumerable<int>? mapIds = null)
    {
        var ids = MobsNamed(name).Select(m => m.Id).ToList();
        if (ids.Count == 0) return null;
        if (mapIds is not null)
            foreach (var mapId in mapIds)
                if (MapSpawns(mapId) is { } spawns && ids.FirstOrDefault(spawns.ContainsKey) is > 0 and var id && MobDetail(id) is { } found)
                    return found;
        foreach (var id in ids.Order())
            if (MobDetail(id) is { } mob) return mob;
        return null;
    }

    /// <summary>The monsters in a kill's name: "X or Y" (the tracker's name for two that give the same EXP) is two.</summary>
    public static string[] MobsIn(string name) => name.Split(" or ");

    /// <summary>The name compared loosely, as <see cref="DropVocabulary"/> does (lower case, no possessives or dots).</summary>
    public static string LooseKey(string name)
    {
        var words = name.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.EndsWith("'s", StringComparison.Ordinal) ? w[..^2] : w.TrimEnd('\''))
            .Select(w => w.Replace(".", ""))
            .Where(w => w.Length > 0);
        return string.Join(' ', words);
    }
}
